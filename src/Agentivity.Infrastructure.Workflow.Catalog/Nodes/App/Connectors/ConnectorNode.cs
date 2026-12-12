using Agentivity.Domain.Arguments;
using Agentivity.Domain.Workflow;
using Agentivity.Infrastructure.Arguments;
using Agentivity.Infrastructure.Web;
using Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;
using Agentivity.Infrastructure.Workflows;
using Agentivity.Infrastructure.Workflows.ControlFlow;
using Agentivity.Infrastructure.Workflows.Interactions;
using Agentivity.Infrastructure.Workflows.Nodes;

namespace Agentivity.Infrastructure.Workflow.Catalog.Nodes.App.Connectors;

/// <summary>
/// One step for one application: a resource, an operation of that resource, and the fields of that operation. Everything is read
/// from its service's <see cref="ConnectorDefinition"/>; a subclass only names the application.
/// </summary>
public abstract class ConnectorNode : ControlFlowNode
{
    private const string ResourceInput = "resource";
    private const string OperationInput = "operation";
    private const string CredentialsInput = "credentials";

    private readonly ConnectorDefinition _definition;
    private readonly ConnectorService _service;
    private readonly InteractionStore? _store;

    /// <summary>The application a node of it declares: its id and name, what the node is for it, the operations it offers, and (on the step) its triggers.</summary>
    internal static NodeApp AppOf(ConnectorDefinition definition, NodeAppRole role, IEnumerable<(string Key, ConnectorResource Resource, ConnectorOperation Operation)> operations, bool withTriggers) =>
        new(
            definition.Id,
            definition.DisplayName,
            role,
            [.. operations.Select(o => new NodeAppOperation(o.Key, $"{o.Resource.Label}: {o.Operation.Label}", o.Operation.Description, o.Operation.Reads, o.Operation.ForAgents))],
            withTriggers ? [.. ConnectorTriggerNames.Of(definition.Id).Select(t => new NodeAppTrigger(t.Id, t.Label, t.Description))] : []
        );

    protected ConnectorNode(string type, ConnectorService service, InteractionStore? store = null)
        : base(type)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _definition = service.Definition;
        ConnectorDefinition definition = _definition;
        _store = store;
        DefineApp(AppOf(definition, NodeAppRole.Step, definition.Operations, withTriggers: true));

        ClearInputPorts();
        DefineInputPort("in", "In", "Entry point", maxConnections: 1);

        ClearOutputPorts();
        DefineOutputPort("out", "Out", "The operation succeeded");
        DefineOutputPort("error", "Error", $"{definition.DisplayName} refused or failed — see 'error'");

        DefineCredentialsInput(CredentialsInput, definition.CredentialsTemplateId, $"The {definition.DisplayName} connection", ui: new ArgumentUiMetadata { Order = 1 }, required: true);
        DefineChoice(ResourceInput, definition.Resources.Select(r => (r.Id, r.Label)), "What the step works on", definition.Resources[0].Id, ui: new ArgumentUiMetadata { Order = 2 }, required: false);
        DefineChoice(
            OperationInput,
            definition.Operations.Select(o => (o.Key, o.Operation.Label)),
            "What the step does",
            definition.Operations.First().Key,
            ui: new ArgumentUiMetadata { Order = 3, ChoicesFollow = ResourceInput, ChoiceNotes = definition.Operations.ToDictionary(o => o.Key, o => o.Operation.Description) },
            required: true
        );

        DefineFields();
        DefinePagination();

        DefineOutput("result", ArgumentType.Structured, "What the service answered: an object, or a list for an operation that lists");
        DefineOutput("count", ArgumentType.Number, "How many items came back");
        DefineOutput("has_more", ArgumentType.Boolean, "True when more items exist than were read");
        DefineOutput("status", ArgumentType.Number, "The HTTP status of a failed call");
        DefineOutput("error", ArgumentType.Text, "Why the operation failed, when it did");

        DefineEffects(definition.Operations.Select(o => o.Operation.Effects).Aggregate(NodeEffects.None, (all, effect) => all | effect));
    }

    private void DefineFields()
    {
        int order = 10;
        foreach (IGrouping<string, (string Key, ConnectorField Field)> shared in _definition.Operations.SelectMany(o => o.Operation.Fields.Select(f => (o.Key, Field: f))).GroupBy(f => f.Field.Name))
        {
            ConnectorField field = shared.First().Field;
            if (shared.Any(f => f.Field.Kind != field.Kind))
            {
                throw new InvalidOperationException($"Connector '{_definition.Id}': input '{field.Name}' has two kinds.");
            }

            string[] shownFor = shared.Select(f => f.Key).ToArray();
            string[] requiredFor = shared.Where(f => f.Field.Required).Select(f => f.Key).ToArray();
            ArgumentUiMetadata ui = new()
            {
                Order = order++,
                Placeholder = field.Placeholder,
                Multiline = field.Kind == ConnectorFieldKind.LongText ? true : null,
                ShowWhen = new Dictionary<string, IReadOnlyList<string>> { [OperationInput] = shownFor },
                RequiredWhen = requiredFor.Length > 0 ? new Dictionary<string, IReadOnlyList<string>> { [OperationInput] = requiredFor } : null,
                LiveList = field.List is { } list ? $"{_definition.Id}/{list}" : null,
                LiveListCredentials = field.List is not null ? CredentialsInput : null,
                LiveListDependsOn = field.List is { } dependent ? _definition.Lists.FirstOrDefault(l => l.Id == dependent)?.DependsOn : null,
            };

            if (field.Kind == ConnectorFieldKind.Choice)
            {
                DefineChoice(field.Name, field.Choices ?? [], field.Description, field.DefaultValue?.ToString(), ArgumentEditorMode.Auto, ui, required: false);
            }
            else
            {
                DefineInput(field.Name, ArgumentTypeOf(field.Kind), field.Description, field.DefaultValue, ui: ui, required: false);
            }
        }
    }

    private void DefinePagination()
    {
        string[] paged = _definition.Operations.Where(o => o.Operation.Pagination is not null).Select(o => o.Key).ToArray();
        if (paged.Length == 0)
        {
            return;
        }

        Dictionary<string, IReadOnlyList<string>> whenPaged = new() { [OperationInput] = paged };
        DefineInput(ConnectorInputs.ReturnAllName, ArgumentType.Boolean, "Read every page, up to what the service can give", false, ui: new ArgumentUiMetadata { Order = 900, ShowWhen = whenPaged }, required: false);
        DefineInput(ConnectorInputs.LimitName, ArgumentType.Number, "The most items read", ConnectorInputs.DefaultLimit, ui: new ArgumentUiMetadata { Order = 901, Min = 1, ShowWhen = whenPaged }, required: false);
    }

    private static ArgumentType ArgumentTypeOf(ConnectorFieldKind kind) =>
        kind switch
        {
            ConnectorFieldKind.Number => ArgumentType.Number,
            ConnectorFieldKind.Boolean => ArgumentType.Boolean,
            ConnectorFieldKind.Json => ArgumentType.Structured,
            ConnectorFieldKind.Files => ArgumentType.FilesRef,
            ConnectorFieldKind.File => ArgumentType.FileRef,
            _ => ArgumentType.Text,
        };

    public override async ValueTask<ControlFlowResult> EvaluateAsync(NodeConfig config, WorkflowRunServices services, CancellationToken cancellationToken = default)
    {
        ArgumentInputValues args = GetInputs(config);
        try
        {
            string key = args.GetText(OperationInput)?.Trim() ?? string.Empty;
            (string _, ConnectorResource _, ConnectorOperation operation) = _definition.Operations.FirstOrDefault(o => o.Key == key);
            if (operation is null)
            {
                throw new ConnectorException($"{_definition.DisplayName} has no operation '{key}'.");
            }

            services.PublishStatus($"{_definition.DisplayName}: {operation.Label}");
            string credentialsId = args.RequireText(CredentialsInput);
            ConnectorSession session = await _service.OpenAsync(credentialsId, cancellationToken).ConfigureAwait(false);
            ConnectorRun run = new(config, credentialsId, _store);
            ConnectorOutcome outcome = await ConnectorService.RunAsync(new ConnectorCall(session, operation, new ConnectorInputs(new NodeArguments(args), operation), services, run), cancellationToken).ConfigureAwait(false);

            return ControlFlowResult.Branch("out", new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["result"] = outcome.Result,
                ["count"] = outcome.Count,
                ["has_more"] = outcome.HasMore,
            });
        }
        catch (ConnectorException ex)
        {
            return Failed(ex.Message, ex.Status);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Failed($"{_definition.DisplayName} did not answer in time.", null);
        }
        catch (Exception ex) when (ex is HttpRequestException or WebRequestDebugException)
        {
            return Failed($"{_definition.DisplayName} could not be reached: {ex.Message}", null);
        }
    }

    private static ControlFlowResult Failed(string message, int? status) =>
        ControlFlowResult.Branch("error", new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { ["error"] = message, ["status"] = status });
}
