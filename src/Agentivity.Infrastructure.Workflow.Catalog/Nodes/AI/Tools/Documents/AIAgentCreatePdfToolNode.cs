using System.Text.Json;
using System.Text.Json.Nodes;
using Agentivity.Domain.Workflow;
using Agentivity.Infrastructure.Arguments;
using Agentivity.Infrastructure.Core.Llm;
using Agentivity.Infrastructure.Core.Llm.Usage;
using Agentivity.Infrastructure.Storage.Files;
using Agentivity.Infrastructure.Workflow.Catalog.Services.Documents.Pdf;
using Agentivity.Infrastructure.Workflows.Nodes;
using Agentivity.Infrastructure.Workflows.Resources;

namespace Agentivity.Infrastructure.Workflow.Catalog.Nodes.AI.Tools.Documents;

/// <summary>
/// Lets an agent make a PDF of what it wrote (a report, a quote, minutes), with the photos of the conversation it names by their id:
/// the agent's counterpart of the step <c>document.create_pdf</c>. The brand (logo, color, footer, page size) is set on the tool by
/// whoever builds the agent; the agent gives the title and the text. The PDF is kept with the execution, and its id given back: the
/// agent can send it (an e-mail tool's attachments) or give it to the person.
/// </summary>
public sealed class AIAgentCreatePdfToolNode : ResourceNode, IAgentTool
{
    private const string ToolName = "create_pdf";

    private const string InputSchema = """
{
  "type": "object",
  "properties": {
    "title": { "type": "string", "description": "The title, at the top of the first page." },
    "content": { "type": "string", "description": "The text in Markdown: headings (#), bold, lists, tables (| a | b |). Show an image of the conversation by its id: ![Kitchen](3f2a…)." },
    "images": { "type": "array", "items": { "type": "string" }, "description": "Optional. Ids of images to place at the end, each under its name, when the text does not show them itself." },
    "file_name": { "type": "string", "description": "Optional. The name of the file, e.g. inspection-12-rue-des-lilas.pdf; the title when not given." }
  },
  "required": ["title", "content"],
  "additionalProperties": false
}
""";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public AIAgentCreatePdfToolNode()
        : base("ai.tools.documents.create_pdf")
    {
        ResourceNodeRegistry.Register(Name, ResourcePortCategory.AIAgentTool);

        DefineMetadata(
            "AI Agent Create PDF Tool",
            "Lets an AI agent make a PDF of what it wrote (Markdown, tables, the photos of the conversation by their id), with the brand set here. Gives back the id of the PDF.",
            "ai.tools.documents",
            whenToUse: "To let an agent produce its report, quote or minutes as a PDF, to send by e-mail or give to the person. The logo, color and footer are set here, once."
        );
        DefineEffects(NodeEffects.None);

        ClearInputPorts();
        ClearOutputPorts();
        DefineResourceOutputPort("resource", "AI Agent Create PDF Tool", ResourcePortCategory.AIAgentTool, maxConnections: -1);

        DefineInput("logo", ArgumentType.FileRef, "A logo, at the top of each page", ui: new ArgumentUiMetadata { Group = "Brand", Order = 10 }, required: false);
        DefineInput("accent_color", ArgumentType.Text, "The brand's color, for the title, the headings and the tables: #1e3a8a", "", ui: new ArgumentUiMetadata { Group = "Brand", Order = 12, Placeholder = "#1e3a8a" }, required: false);
        DefineInput("footer", ArgumentType.Text, "A line at the bottom of each page, beside the page number", "", ui: new ArgumentUiMetadata { Group = "Brand", Order = 14 }, required: false);
        DefineChoice("page_size", [("A4", "A4"), ("Letter", "Letter"), ("Legal", "Legal"), ("A5", "A5"), ("A3", "A3")], "The size of the pages", "A4", ui: new ArgumentUiMetadata { Group = "File", Order = 20 }, required: false);

        DefineIcon(NodeIcon.Material(0xe415, "#dc2626"));
    }

    public ValueTask<IReadOnlyList<JsonObject>> ListToolsAsync(ResourceBinding binding, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult<IReadOnlyList<JsonObject>>([
            LlmToolDefinitionJson.Create(
                ToolName,
                "Make a PDF of a text you wrote (Markdown: headings, lists, tables), with images of the conversation shown by their id: ![Kitchen](<id>). Returns the PDF's file_id, to send it or give it.",
                InputSchema
            ),
        ]);
    }

    public async ValueTask<JsonObject> CallToolAsync(ResourceBinding binding, string toolName, JsonElement arguments, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(toolName);
        if (!string.Equals(ToolName, toolName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Tool '{toolName}' is not exposed by this node.");

        string? Text(string name) => arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        var content = Text("content");
        if (string.IsNullOrWhiteSpace(content))
            return McpToolResultJson.CreateFailedResult("The 'content' argument is required: the text of the PDF, in Markdown.", "invalid_arguments");
        object? images = arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty("images", out var given) && given.ValueKind == JsonValueKind.Array ? given.Clone() : null;

        try
        {
            var made = await PdfMaker
                .MakeAsync(
                    new PdfInputs(Text("title"), content, images, (object?)binding.GetStructured("logo") ?? binding.GetString("logo"), binding.GetString("accent_color"), binding.GetString("page_size"), binding.GetString("footer"), Text("file_name")),
                    LlmCallScope.Current?.ExecutionId,
                    null,
                    cancellationToken
                )
                .ConfigureAwait(false);
            var payload = new { ok = true, file_id = made.File.Id, name = made.File.Name, pages = made.Pages, size_bytes = made.File.SizeBytes };
            return McpToolResultJson.CreateTextResult(JsonSerializer.Serialize(payload, Json), false);
        }
        catch (PdfCompositionException refused)
        {
            return McpToolResultJson.CreateFailedResult(refused.Message, "pdf_refused");
        }
    }
}
