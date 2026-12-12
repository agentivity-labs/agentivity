using System.Text.Json;
using System.Text.Json.Nodes;
using Agentivity.Domain.Arguments;
using Agentivity.Domain.Workflow;
using Agentivity.Infrastructure.Core.Llm;
using Agentivity.Infrastructure.Web;
using Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;
using Agentivity.Infrastructure.Workflows.Nodes;
using Agentivity.Infrastructure.Workflows.Resources;

namespace Agentivity.Infrastructure.Workflow.Catalog.Nodes.App.Connectors;

/// <summary>
/// Gives an agent an application, one tool per operation, generated from the same description as the step. What the agent may do
/// is decided here, not by its prompt: reading is on by default, anything that changes something is off until it is allowed. A tool
/// that is not allowed is never advertised, and is refused if it is called anyway.
/// </summary>
public abstract class ConnectorToolNode : ResourceNode, IAgentTool
{
    private const int MaxItems = 100;

    private readonly ConnectorDefinition _definition;
    private readonly ConnectorService _service;

    /// <param name="category">What it plugs into: an agent's tools, or, for a channel that also has tools, its human loop channel.</param>
    protected ConnectorToolNode(string type, ConnectorService service, NodeIcon icon, ResourcePortCategory? category = null)
        : base(type)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _definition = service.Definition;
        ConnectorDefinition definition = _definition;
        ResourceNodeRegistry.Register(Name, category ?? ResourcePortCategory.AIAgentTool);
        DefineApp(ConnectorNode.AppOf(definition, category == ResourcePortCategory.InteractionChannel ? NodeAppRole.Channel : NodeAppRole.AgentTool, Offered(), withTriggers: false));

        DefineMetadata(
            $"AI Agent {definition.DisplayName} Tool",
            $"Gives an agent {definition.DisplayName}: one tool per operation you allow on this node.",
            "ai.tools.apps",
            whenToUse: $"For an agent that decides by itself when to use {definition.DisplayName}. Reading is allowed by default; allow only the changes the job needs. In a fixed workflow, use the {definition.DisplayName} step instead."
        );
        DefineEffects(Offered().Select(o => o.Operation.Effects).Aggregate(NodeEffects.None, (all, effect) => all | effect));

        ClearInputPorts();
        ClearOutputPorts();
        DefineResourceOutputPort("resource", $"AI Agent {definition.DisplayName} Tool", category ?? ResourcePortCategory.AIAgentTool, maxConnections: -1);

        DefineCredentialsInput("credentials", definition.CredentialsTemplateId, $"The {definition.DisplayName} connection", ui: new ArgumentUiMetadata { Group = "Connection", Order = 0 }, required: true);
        DefineInput("tool_name_prefix", ArgumentType.Text, $"Prefix of this instance's tool names. Required when an agent has more than one {definition.DisplayName} tool connected.", definition.Id, ui: new ArgumentUiMetadata { Group = "Tools", Order = 1 }, required: false);

        int order = 10;
        foreach ((string key, ConnectorResource resource, ConnectorOperation operation) in Offered())
        {
            DefineInput(Permission(key), ArgumentType.Boolean, operation.Description, operation.Reads, ui: new ArgumentUiMetadata { Group = $"Permissions: {resource.Label}", Order = order++ }, required: false);
        }

        DefineIcon(icon);
    }

    /// <summary>What an agent can use at all: waiting for a person is a step's job, an agent has its own way to ask.</summary>
    private IEnumerable<(string Key, ConnectorResource Resource, ConnectorOperation Operation)> Offered() => _definition.Operations.Where(o => o.Operation.ForAgents);

    private static string Permission(string key) => $"allow_{key.Replace('.', '_')}";

    private static bool Allowed(ResourceBinding binding, string key, ConnectorOperation operation) => binding.GetBool(Permission(key)) ?? operation.Reads;

    private string Prefix(ResourceBinding binding) => binding.GetString("tool_name_prefix")?.Trim() is { Length: > 0 } prefix ? prefix : _definition.Id;

    private static string ToolName(string prefix, string key) => $"{prefix}_{key.Replace('.', '_')}";

    public ValueTask<IReadOnlyList<JsonObject>> ListToolsAsync(ResourceBinding binding, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string prefix = Prefix(binding);
        IReadOnlyList<JsonObject> tools = Offered().Where(o => Allowed(binding, o.Key, o.Operation)).Select(o => LlmToolDefinitionJson.Create(ToolName(prefix, o.Key), o.Operation.Description, Schema(o.Operation).ToJsonString())).ToList();
        return ValueTask.FromResult(tools);
    }

    public async ValueTask<JsonObject> CallToolAsync(ResourceBinding binding, string toolName, JsonElement arguments, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(toolName);
        string prefix = Prefix(binding);
        (string key, ConnectorResource _, ConnectorOperation operation) = Offered().FirstOrDefault(o => string.Equals(ToolName(prefix, o.Key), toolName, StringComparison.OrdinalIgnoreCase));
        if (operation is null)
        {
            return Refused($"Unknown tool '{toolName}'.");
        }

        if (!Allowed(binding, key, operation))
        {
            return Refused($"'{toolName}' is not allowed on this agent.");
        }

        try
        {
            ConnectorSession session = await _service.OpenAsync(binding.GetString("credentials") ?? string.Empty, cancellationToken).ConfigureAwait(false);
            ConnectorInputs inputs = new(new ToolArguments(arguments), operation);
            ConnectorOutcome outcome = await ConnectorService.RunAsync(new ConnectorCall(session, operation, inputs, null, ConnectorRun.None), cancellationToken).ConfigureAwait(false);
            return new JsonObject { ["ok"] = true, ["result"] = outcome.Result, ["count"] = outcome.Count, ["has_more"] = outcome.HasMore };
        }
        catch (ConnectorException ex)
        {
            return Refused(ex.Message);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Refused($"{_definition.DisplayName} did not answer in time.");
        }
        catch (Exception ex) when (ex is HttpRequestException or WebRequestDebugException)
        {
            return Refused($"{_definition.DisplayName} could not be reached: {ex.Message}");
        }
    }

    private static JsonObject Refused(string message) => new() { ["ok"] = false, ["error"] = message };

    private static JsonObject Schema(ConnectorOperation operation)
    {
        JsonObject properties = [];
        foreach (ConnectorField field in operation.Fields)
        {
            JsonObject property = new() { ["description"] = field.Description };
            if (field.Kind == ConnectorFieldKind.Files)
            {
                property["type"] = "array";
                property["items"] = new JsonObject { ["type"] = "string" };
                property["description"] = $"{field.Description}: the ids of files (a PDF you made, the photos of the conversation).";
            }
            else if (field.Kind == ConnectorFieldKind.File)
            {
                property["type"] = "string";
                property["description"] = $"{field.Description}: the id of a file (a PDF you made, a photo of the conversation).";
            }
            else if (TypeOf(field.Kind) is { } type)
            {
                property["type"] = type;
            }

            if (field.Choices is { } choices)
            {
                property["enum"] = new JsonArray(choices.Select(c => (JsonNode?)c.Value).ToArray());
            }

            properties[field.Name] = property;
        }

        if (operation.Pagination is not null)
        {
            properties[ConnectorInputs.LimitName] = new JsonObject { ["type"] = "integer", ["description"] = $"How many at most (default {ConnectorInputs.DefaultLimit}, up to {MaxItems})." };
        }

        return new JsonObject
        {
            ["type"] = "object",
            ["properties"] = properties,
            ["required"] = new JsonArray(operation.Fields.Where(f => f.Required).Select(f => (JsonNode?)f.Name).ToArray()),
            ["additionalProperties"] = false,
        };
    }

    private static string? TypeOf(ConnectorFieldKind kind) =>
        kind switch
        {
            ConnectorFieldKind.Number => "number",
            ConnectorFieldKind.Boolean => "boolean",
            ConnectorFieldKind.Json => null,
            _ => "string",
        };

    /// <summary>What the model sent. It never reads every page: an agent asks for what it needs.</summary>
    private sealed class ToolArguments(JsonElement arguments) : IConnectorArguments
    {
        private JsonElement? Find(string name) => arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty(name, out JsonElement found) && found.ValueKind != JsonValueKind.Null ? found : null;

        public string? Text(string name) => Find(name) is { } value ? (value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText()) : null;

        public bool? Flag(string name) => name != ConnectorInputs.ReturnAllName && Find(name) is { ValueKind: JsonValueKind.True or JsonValueKind.False } value ? value.GetBoolean() : null;

        public double? Number(string name) => Find(name) is { ValueKind: JsonValueKind.Number } value ? value.GetDouble() : null;

        public int? Whole(string name)
        {
            int? value = Number(name) is { } number ? (int)number : null;
            return name == ConnectorInputs.LimitName ? Math.Min(value ?? ConnectorInputs.DefaultLimit, MaxItems) : value;
        }

        public JsonElement? Json(string name) => Find(name);

        public object? Raw(string name) => Find(name);
    }
}
