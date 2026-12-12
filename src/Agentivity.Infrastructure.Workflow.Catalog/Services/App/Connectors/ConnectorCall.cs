using System.Text.Json;
using System.Text.Json.Nodes;
using Agentivity.Infrastructure.Arguments;
using Agentivity.Infrastructure.Workflows;
using Agentivity.Infrastructure.Workflows.Interactions;
using Agentivity.Infrastructure.Workflows.Nodes;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>One run of one operation, for the operations written as code.</summary>
public sealed record ConnectorCall(ConnectorSession Session, ConnectorOperation Operation, ConnectorInputs Inputs, WorkflowRunServices? Services, ConnectorRun Run);

/// <summary>What an operation needs of the run it belongs to, to pause it for a person.</summary>
public sealed class ConnectorRun(NodeConfig? config, string credentialsId, InteractionStore? store)
{
    /// <summary>Outside a run: an agent's tool, which never waits.</summary>
    public static ConnectorRun None { get; } = new(null, string.Empty, null);

    public string NodeId => config?.Node.Id ?? string.Empty;
    public string CredentialsId => credentialsId;

    /// <summary>The reply that resumed this step, once.</summary>
    public InteractionResponse? TakeResponse()
    {
        if (config is null)
        {
            return null;
        }

        string key = $"__interaction_response_{config.Node.Id}";
        if (config.State.TryGetValue(key, out object? found) && found is InteractionResponse response)
        {
            _ = config.State.Remove(key);
            return response;
        }

        return null;
    }

    public async Task SuspendAsync(InteractionRequest request, CancellationToken cancellationToken)
    {
        await (store ?? throw new InvalidOperationException("This step cannot wait for a person.")).SaveRequestAsync(request, cancellationToken).ConfigureAwait(false);
        throw new WorkflowSuspendedException(request);
    }
}

/// <summary>The values of the current operation's fields, placed where the service expects them. What stayed in a hidden field is never sent.</summary>
public interface IConnectorArguments
{
    string? Text(string name);
    bool? Flag(string name);
    int? Whole(string name);
    double? Number(string name);
    JsonElement? Json(string name);

    /// <summary>The value as it was given (a file, a list of files…); its JSON unless said otherwise.</summary>
    object? Raw(string name) => Json(name);
}

/// <summary>The inputs of a step.</summary>
public sealed class NodeArguments(ArgumentInputValues args) : IConnectorArguments
{
    public string? Text(string name) => args.GetText(name);

    public bool? Flag(string name) => args.GetBoolean(name);

    public int? Whole(string name) => args.GetInt(name);

    public double? Number(string name) => args.GetDouble(name);

    public JsonElement? Json(string name) => args.GetJsonElement(name);

    public object? Raw(string name) => args.GetRaw(name);
}

public sealed class ConnectorInputs(IConnectorArguments args, ConnectorOperation operation)
{
    public const string ReturnAllName = "return_all";
    public const string LimitName = "limit";
    public const int DefaultLimit = 50;

    public bool All => args.Flag(ReturnAllName) == true;
    public int Limit => args.Whole(LimitName) ?? DefaultLimit;

    public string? Text(string name) => args.Text(name)?.Trim() is { Length: > 0 } text ? text : null;

    public string Require(string name) => Text(name) ?? throw new ConnectorException($"This operation needs '{name}'.");

    public int? Number(string name) => args.Whole(name);

    public bool? Flag(string name) => args.Flag(name);

    /// <summary>The value of the field <paramref name="name"/> as it was given (a file, a list of files…).</summary>
    public object? Raw(string name) => args.Raw(name);

    /// <summary>The files of the field <paramref name="name"/>, read and checked against what <paramref name="service"/> takes.</summary>
    public Task<IReadOnlyList<Agentivity.Infrastructure.Workflow.Catalog.Services.Communication.EmailAttachment>> AttachmentsAsync(string name, long mostBytes, string service, CancellationToken cancellationToken) =>
        Agentivity.Infrastructure.Workflow.Catalog.Services.Communication.EmailAttachments.ReadAsync(args.Raw(name), mostBytes, service, cancellationToken);

    public JsonNode? Json(string name)
    {
        JsonElement? element = args.Json(name);
        if (element is not { } value || value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return null;
        }

        try
        {
            // Text holding JSON, as a person types it or a step hands it.
            string json = value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : value.GetRawText();
            return string.IsNullOrWhiteSpace(json) ? null : JsonNode.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new ConnectorException($"'{name}' is not valid JSON: {ex.Message}");
        }
    }

    internal void CheckRequired()
    {
        string[] missing = operation.Fields.Where(f => f.Required && !Has(f)).Select(f => f.Name).ToArray();
        if (missing.Length > 0)
        {
            throw new ConnectorException($"{operation.Label} needs {string.Join(", ", missing)}.");
        }
    }

    private bool Has(ConnectorField field) => Value(field) is not null;

    private JsonNode? Value(ConnectorField field) =>
        field.Kind switch
        {
            ConnectorFieldKind.Number => args.Number(field.Name) is { } number ? JsonValue.Create(number % 1 == 0 ? (long)number : number) : null,
            ConnectorFieldKind.Boolean => args.Flag(field.Name) is { } flag ? JsonValue.Create(flag) : null,
            ConnectorFieldKind.Json => Json(field.Name),
            ConnectorFieldKind.Files or ConnectorFieldKind.File => null,
            _ => Text(field.Name) is { } text ? JsonValue.Create(text) : null,
        };

    internal (string Path, Dictionary<string, string> Query, JsonObject? Body) Place(string path)
    {
        Dictionary<string, string> query = [];
        JsonObject? body = operation.Method == HttpMethod.Get ? null : [];
        foreach (ConnectorField field in operation.Fields)
        {
            if (Value(field) is not { } value)
            {
                continue;
            }

            string target = field.Target ?? field.Name;
            switch (field.Place)
            {
                case ConnectorFieldPlace.Path:
                    path = path.Replace($"{{{target}}}", Uri.EscapeDataString(ConnectorJson.Text(value) ?? value.ToJsonString()), StringComparison.Ordinal);
                    break;
                case ConnectorFieldPlace.Query:
                    query[target] = ConnectorJson.Text(value) ?? value.ToJsonString();
                    break;
                case ConnectorFieldPlace.Body when body is not null:
                    ConnectorJson.Write(body, target, value);
                    break;
            }
        }

        return (path, query, body);
    }
}
