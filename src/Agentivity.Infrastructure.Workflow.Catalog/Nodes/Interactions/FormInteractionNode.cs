using Agentivity.Domain.Arguments;
using Agentivity.Domain.Workflow;
using System.Collections.Frozen;
using System.Text.Json;
using Agentivity.Infrastructure.Arguments;
using Agentivity.Infrastructure.Workflows;
using Agentivity.Infrastructure.Workflows.Interactions;
using Agentivity.Infrastructure.Workflows.Nodes;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Nodes.Interactions;

/// <summary>
/// Structured form interaction node for web-style channels that collect explicit field values.
/// Suspends workflow until the user submits the requested form data.
/// </summary>
public sealed class FormInteractionNode : BaseInteractionNode
{
    public FormInteractionNode(InteractionStore store, ILogger<FormInteractionNode> logger)
        : base("interaction.form", store, logger)
    {
        DefineMetadata("Form Interaction", "Collects structured form input through the connected channel", "interaction", whenToUse: "To ask a person to fill in a few fields, described as a JSON list of fields, and wait for the answer before going on, for example an approval with a comment. For a free-text message, use Human Interaction instead.");
        DefineEffects(NodeEffects.SendsMessage);

        // A form comes after a step and leads to the next, like Human Interaction: the workflows already link it by these ports.
        DefineInputPort("in", "In", "Entry point", maxConnections: 1);
        DefineOutputPort("out", "Out", "The answer was given");

        DefineInput("title", ArgumentType.Text, "Title shown to the user", required: false);
        DefineInput("description", ArgumentType.Text, "Description/instructions", ui: new ArgumentUiMetadata { Multiline = true, Rows = 4 }, required: false);
        DefineInput("files", ArgumentType.FilesRef, "Files shown with it: the photos, the PDF to approve. The chat shows the images and opens the documents", required: false);
        DefineList(
            "fields",
            "The fields the person fills in, in their order.",
            [
                new ListEntryProperty("name", "text", "Its name, the output that gives its value: {{step.name}}.", Required: true),
                new ListEntryProperty("label", "text", "What the person reads.", Required: true),
                new ListEntryProperty("type", "choice", "What is typed in: one line, several lines (a comment, a long text), a number, yes or no, one of the options, a date, a file, several files, a photo, several photos.", Choices: ["text", "multilineText", "number", "boolean", "choice", "date", "file", "files", "image", "images"], Default: "text"),
                new ListEntryProperty("required", "boolean", "Whether it must be filled in.", Default: true),
                new ListEntryProperty("options", "text_list", "The options, for a choice."),
                new ListEntryProperty("hint", "text", "A help shown under it."),
            ],
            required: true
        );

        DefineOutput("response_data", ArgumentType.Text, "User response as JSON");
        DefineOutput("responded_by", ArgumentType.Text, "Who responded");
        DefineOutput("outcome", ArgumentType.Text, "Response outcome");

        DefineIcon(NodeIcon.Material(0xe8d2, "#14b8a6"));
    }

    public override ValueTask<NodeResult> ExecuteAsync(NodeConfig config, WorkflowRunServices services, CancellationToken cancellationToken = default)
    {
        if (StartMessageAnswer(config) is { } answer)
        {
            config.State[StartMessageTakenKey] = true;
            services.PublishStatus("The message the run started with answers the form");
            return ValueTask.FromResult(MapResponse(answer));
        }

        return base.ExecuteAsync(config, services, cancellationToken);
    }

    /// <summary>
    /// The message a run was started with, as the answer of its first form, when nothing else could read it: a person who typed what
    /// they want to start a workflow is not asked it again. Only a form of one text field, the first form of the run, in a workflow
    /// that reads its start message nowhere (no {{input}}) — then that message was meant for this question.
    /// </summary>
    internal InteractionResponse? StartMessageAnswer(NodeConfig config)
    {
        if (config.State.ContainsKey(StartMessageTakenKey) || config.State.ContainsKey($"__interaction_response_{config.Node.Id}"))
            return null;
        if (!config.State.TryGetValue("input", out var given) || given?.ToString() is not { } message || string.IsNullOrWhiteSpace(message))
            return null;
        if (ReadsStartMessage(config.Definition))
            return null;

        IReadOnlyList<InteractionField> fields;
        try
        {
            fields = ParseFields(GetInputs(config));
        }
        catch (InvalidOperationException)
        {
            return null;
        }

        if (fields is not [{ Type: InteractionFieldType.Text or InteractionFieldType.MultilineText } field])
            return null;
        return new InteractionResponse
        {
            RequestId = Guid.Empty,
            Outcome = InteractionOutcome.Submitted,
            Data = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { [field.Name] = message.Trim() },
            RespondedBy = "start message",
        };
    }

    // Whether a step of the workflow reads the message the run started with ({{input}}, {{input.…}}).
    private static bool ReadsStartMessage(WorkflowEntity definition) =>
        definition.Nodes.Any(n => n.Parameters.ValueKind != JsonValueKind.Undefined
            && System.Text.RegularExpressions.Regex.IsMatch(n.Parameters.GetRawText(), @"\{\{\s*input\s*(\}\}|\.)"));

    protected override InteractionRequest BuildRequest(NodeConfig config, WorkflowRunServices services, ChannelBinding channel)
    {
        ArgumentInputValues args = GetInputs(config);
        int timeout = channel.Properties.GetInt("timeout_minutes") ?? 60;

        return new InteractionRequest
        {
            Id = Guid.NewGuid(),
            RunId = services.RunId,
            NodeId = config.Node.Id,
            Kind = InteractionKind.Input,
            ChannelType = channel.ChannelType,
            Title = args.GetText("title") ?? "Input required",
            Description = args.GetText("description"),
            Respondent = channel.Respondent,
            Fields = ParseFields(args),
            Timeout = timeout > 0 ? TimeSpan.FromMinutes(timeout) : null,
            // Same fix as HumanInteractionNode.BuildRequest: these were never set at all here, so
            // a chat-backed channel (ai.interactions.chat) had no ExecutionId to find this
            // execution's thread by, and no StreamId to route its published events to.
            ExecutionId = services.ExecutionId,
            StreamId = services.StreamId,
            Metadata = HumanInteractionNode.WithFiles(args),
        };
    }

    protected override NodeResult MapResponse(InteractionResponse response)
    {
        // Prefer structured Data; fall back to parsing ResponseText as JSON
        // (the Flutter client sends field values as a JSON-encoded string in ResponseText).
        // A channel with no values to give (a free reply in the chat) hands an empty Data: the text is read then.
        var data = response.Data is { Count: > 0 } given ? given : null;
        if (data is null && !string.IsNullOrWhiteSpace(response.ResponseText))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<Dictionary<string, object?>>(response.ResponseText, new JsonSerializerOptions(JsonSerializerDefaults.Web));
                if (parsed is not null)
                    data = parsed;
            }
            catch (JsonException)
            { /* free-text response — not JSON */
            }
        }

        var result = NodeResult.Create().AddText("response_data", data is not null ? JsonSerializer.Serialize(data) : response.ResponseText ?? string.Empty).AddText("responded_by", response.RespondedBy ?? string.Empty).AddText("outcome", response.Outcome.ToString());

        // The values a person gave with their types (a photo is an image, a file a file): each one an output of its own type.
        if (response.Values is { Count: > 0 } values)
        {
            foreach (var value in values)
                result = WithValue(result, value.Name, value.Value);
            return result;
        }

        // Expose each field value as an individual output so templates can use {{field_name}} directly, with its own type: a
        // yes/no is a boolean, a number a number. Given as text, a "no" came out as "False", which reads as true where it is tested.
        if (data is not null)
            foreach (var kvp in data)
                result = WithField(result, kvp.Key, Agentivity.Infrastructure.Execution.Executable.NamedOutputs.Normalize(kvp.Value));

        return result;
    }

    // A value given as an output of the step, of its own type. A day, an instant and a structured value are written as texts until
    // the steps of a workflow carry those types themselves.
    private static NodeResult WithValue(NodeResult result, string name, TypedValue value) =>
        value.Value switch
        {
            string text => result.AddText(name, text),
            decimal number => result.AddNumber(name, (double)number),
            bool yes => result.AddBoolean(name, yes),
            IReadOnlyList<string> texts => result.AddTextList(name, texts),
            ImageRef image => result.AddImageRef(name, image),
            WorkflowImagesRef images => result.AddImagesRef(name, images),
            AudioRef audio => result.AddAudioRef(name, audio),
            FileRef file => result.AddFileRef(name, file),
            IReadOnlyList<FileRef> files => result.AddFilesRef(name, files),
            DateOnly day => result.AddText(name, day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)),
            DateTimeOffset instant => result.AddText(name, instant.ToString("O", System.Globalization.CultureInfo.InvariantCulture)),
            System.Text.Json.Nodes.JsonNode node => result.AddText(name, node.ToJsonString()),
            AssetReference asset => result.AddText(name, asset.Id),
            CredentialsReference credentials => result.AddText(name, credentials.Id),
            _ => result.AddText(name, value.ToString()),
        };

    private static NodeResult WithField(NodeResult result, string name, object? value) =>
        value switch
        {
            bool yes => result.AddBoolean(name, yes),
            int number => result.AddNumber(name, number),
            long number => result.AddNumber(name, number),
            double number => result.AddNumber(name, number),
            decimal number => result.AddNumber(name, (double)number),
            IReadOnlyList<string> texts => result.AddTextList(name, texts),
            string text => result.AddText(name, text),
            null => result.AddText(name, string.Empty),
            _ => result.AddText(name, JsonSerializer.Serialize(value)),
        };

    // The types of a field, as written in its entry (the Studio writes the names of InteractionFieldType).
    private static readonly FrozenDictionary<string, InteractionFieldType> FieldTypes = new Dictionary<string, InteractionFieldType>(StringComparer.OrdinalIgnoreCase)
    {
        ["text"] = InteractionFieldType.Text,
        ["multilineText"] = InteractionFieldType.MultilineText,
        ["number"] = InteractionFieldType.Number,
        ["boolean"] = InteractionFieldType.Boolean,
        ["choice"] = InteractionFieldType.Choice,
        ["date"] = InteractionFieldType.Date,
        ["file"] = InteractionFieldType.File,
        ["files"] = InteractionFieldType.Files,
        ["image"] = InteractionFieldType.Image,
        ["images"] = InteractionFieldType.Images,
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    // The words a person or a model is likely to write for the same types.
    private static readonly FrozenDictionary<string, InteractionFieldType> FieldTypeWords = new Dictionary<string, InteractionFieldType>(StringComparer.OrdinalIgnoreCase)
    {
        ["multiline"] = InteractionFieldType.MultilineText,
        ["multiline_text"] = InteractionFieldType.MultilineText,
        ["textarea"] = InteractionFieldType.MultilineText,
        ["string"] = InteractionFieldType.Text,
        ["bool"] = InteractionFieldType.Boolean,
        ["select"] = InteractionFieldType.Choice,
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The fields of the form. A field that cannot be read stops the step with what is wrong: a form shown with fewer fields,
    /// or none, went on with the answers missing and nothing to say why.
    /// </summary>
    internal static IReadOnlyList<InteractionField> ParseFields(ArgumentInputValues args)
    {
        var fields = new List<InteractionField>();
        // A text that is not a list (written by hand) is read as such, for the step to say so.
        var given = args.GetJsonElement("fields") ?? (args.GetText("fields") is { Length: > 0 } text ? JsonSerializer.SerializeToElement(text) : null);
        foreach (var (entry, index) in (ListEntries.Read(given, "fields") ?? []).Select((e, i) => (e, i + 1)))
        {
            var name = Text(entry, "name")?.Trim();
            if (string.IsNullOrEmpty(name))
                throw new InvalidOperationException($"Field {index} of the form has no name.");
            var typeName = Text(entry, "type") ?? "text";
            if (!FieldTypes.TryGetValue(typeName, out var type) && !FieldTypeWords.TryGetValue(typeName, out type))
                throw new InvalidOperationException($"The field '{name}' is of type '{typeName}', which a form does not have: text, multilineText, number, boolean, choice, date, file.");
            var options = entry.TryGetProperty("options", out var o) && o.ValueKind == JsonValueKind.Array ? o.EnumerateArray().Select(v => v.ToString()).Where(v => v.Length > 0).ToList() : null;
            if (type == InteractionFieldType.Choice && options is not { Count: > 0 })
                throw new InvalidOperationException($"The field '{name}' is a choice with no options.");

            fields.Add(
                new InteractionField
                {
                    Name = name,
                    Label = Text(entry, "label") is { Length: > 0 } label ? label : name,
                    Type = type,
                    Required = !entry.TryGetProperty("required", out var required) || required.ValueKind != JsonValueKind.False,
                    Hint = Text(entry, "hint"),
                    Options = options,
                }
            );
        }

        return fields;
    }

    private static string? Text(JsonElement entry, string name) => entry.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
