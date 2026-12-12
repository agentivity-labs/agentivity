using Agentivity.Domain.Arguments;
using Agentivity.Domain.Workflow;
using Agentivity.Infrastructure.Core.Llm;
using Agentivity.Infrastructure.Storage.Files;
using Agentivity.Infrastructure.Workflow.Catalog.Services.Documents.Pdf;
using Agentivity.Infrastructure.Workflows.Resources;
using Agentivity.Infrastructure.Arguments;
using Agentivity.Infrastructure.Workflow.Catalog.Services.Documents;
using Agentivity.Infrastructure.Workflow.Catalog.Services.Documents.Models;
using Agentivity.Infrastructure.Workflow.Services.Media;
using Agentivity.Infrastructure.Workflows;
using Agentivity.Infrastructure.Workflows.ControlFlow;
using Agentivity.Infrastructure.Workflows.Nodes;

namespace Agentivity.Infrastructure.Workflow.Catalog.Nodes.Documents;

/// <summary>
/// Reads a document's text as Markdown — the workflow-graph front door to
/// <see cref="IDocumentTextExtractionDispatcher"/>. Deliberately one node for every supported
/// format (not one node per format, unlike the web scrapers' Direct/Firecrawl/Jina trio): those
/// are alternative *providers* for the same job that a workflow author picks between, where this
/// is one job whose *implementation* varies by the file's own format — the author never chooses,
/// the extension does. See the dispatcher's own doc comment for how that split of responsibility
/// is drawn between this node (thin: reads inputs, branches on the result) and the service layer
/// (all the actual reading).
/// </summary>
public sealed class DocumentExtractTextNode : ControlFlowNode
{
    private readonly IDocumentTextExtractionDispatcher _dispatcher;
    private readonly UploadCacheService _uploads;

    // Built directly, same as AIAgentDirectWebScraperToolNode builds its own DirectWebScraperService
    // — none of these extractors need anything from the DI container (no HTTP client, no
    // credentials), so there's nothing a container would give this node that it can't already
    // construct itself. Adding a format is adding one more entry to this list.
    public DocumentExtractTextNode(UploadCacheService uploads)
        : base("document.extract_text")
    {
        _uploads = uploads ?? throw new ArgumentNullException(nameof(uploads));
        _dispatcher = DefaultDocumentExtraction.CreateDispatcher();

        DefineMetadata(
            "Extract Document Text",
            "Reads a PDF, Word (.docx), or plain-text/Markdown file — a file of the workspace, an uploaded file (file_id) or raw bytes (file_base64) — and returns its content as Markdown, ready for an LLM prompt. A scanned PDF or a photo of a document is read by the vision model connected.",
            "documents",
            whenToUse: "To get the text of a PDF, Word (.docx), text or Markdown file a person uploaded, so an AI step can read it; with a vision model connected, also a scan or a photo of a document (an invoice photographed, a signed contract scanned). Not for web pages: use Scrape Web Page instead."
        );
        DefineEffects(NodeEffects.None);

        ClearInputPorts();
        DefineInputPort("in", "In", "Entry point", maxConnections: 1);

        ClearOutputPorts();
        DefineOutputPort("extracted", "Extracted", "The document's text was read successfully");
        DefineOutputPort("failed", "Failed", "The document could not be read — see 'error'");

        // A model that sees images, for what holds no text: a scan, a photo of a document. Optional: a text document needs none.
        DefineResourceInputPort("llm_model", "Vision model", ResourcePortCategory.LlmModel, "A model that sees images, to read a scanned PDF or a photo of a document (optional)", isRequired: false);

        DefineInput(
            "file",
            ArgumentType.FileRef,
            "A file of the workspace: a PDF, a Word file, a photo or a scan of a document (an upload, a file a step made, a photo of the conversation) — use this, file_id or file_base64",
            ui: new ArgumentUiMetadata { Group = "Document", Order = 3 },
            required: false
        );
        DefineInput(
            "file_id",
            ArgumentType.Text,
            "Reference of an uploaded file (the fileId a SourceInput upload returns) — use this OR file_base64. The file name and format come from the upload",
            ui: new ArgumentUiMetadata { Group = "Document", Order = 5 },
            required: true
        );
        DefineInput(
            "file_base64",
            ArgumentType.Text,
            "The document's raw bytes, base64-encoded — use this OR file_id",
            ui: new ArgumentUiMetadata { Group = "Document", Order = 10, Multiline = true, Rows = 4 },
            required: true
        );
        DefineInput(
            "file_name",
            ArgumentType.Text,
            "Original file name, including its extension (e.g. 'resume.pdf') — the extension is what selects PDF, Word, or plain-text reading. Required with file_base64; taken from the upload when file_id is given",
            ui: new ArgumentUiMetadata { Group = "Document", Order = 20 },
            required: true
        );

        DefineOutput("markdown", ArgumentType.Text, "The document's content as Markdown — headings, lists and emphasis preserved where the source format carries them");
        DefineOutput("text", ArgumentType.Text, "The same content with Markdown syntax stripped, for word counts or search");
        DefineOutput("format", ArgumentType.Text, "Which extractor read the file: 'pdf', 'docx', 'text', or 'vision' for a scan or a photo read by the model");
        DefineOutput("metadata", ArgumentType.Structured, "Extraction details (e.g. page_count, word_count) as a JSON object");
        DefineOutput("error", ArgumentType.Text, "Why extraction failed, when it did");

        DefineIcon(NodeIcon.Embedded("file"));
    }

    public override async ValueTask<ControlFlowResult> EvaluateAsync(NodeConfig config, WorkflowRunServices services, CancellationToken cancellationToken = default)
    {
        ArgumentInputValues args = GetInputs(config);
        string? fileId = args.GetText("file_id")?.Trim();
        object? given = args.GetRaw("file");
        string fileName;
        string? mimeType = null;
        byte[] content;

        if (given is not null && !(given is string text && string.IsNullOrWhiteSpace(text)))
        {
            // A file of the workspace: an upload, a photo of the conversation, a file a step made.
            FileRef? file = WorkspaceFiles.Current is { } files ? await files.ResolveAsync(given, cancellationToken).ConfigureAwait(false) : null;
            byte[]? stored = file is null ? null : await WorkspaceFiles.Current!.ReadAllBytesAsync(file, cancellationToken).ConfigureAwait(false);
            if (file is null || stored is null)
            {
                return Failed("file", "The file given is not a file of the workspace any more: it was removed, or it is no longer kept. Ask for the document again.");
            }

            fileName = string.IsNullOrWhiteSpace(args.GetText("file_name")) ? file.Name ?? file.Id : args.RequireText("file_name");
            mimeType = file.MimeType;
            content = stored;
        }
        else if (!string.IsNullOrEmpty(fileId))
        {
            UploadRef? upload = await _uploads.FindAsync(fileId, cancellationToken).ConfigureAwait(false);
            byte[]? stored = upload is null ? null : await _uploads.ReadBytesAsync(fileId, cancellationToken).ConfigureAwait(false);
            if ((upload is null || stored is null) && WorkspaceFiles.Current is { } files && await files.FindAsync(fileId, cancellationToken).ConfigureAwait(false) is { } kept)
            {
                // The id of a file the workspace keeps (a photo of the conversation, a file a step made).
                stored = await files.ReadAllBytesAsync(kept.File, cancellationToken).ConfigureAwait(false);
                upload = stored is null ? null : new UploadRef(kept.File.Id, kept.File.Name ?? kept.File.Id, kept.File.MimeType ?? FileRef.GuessMimeType(kept.File.Name), stored.LongLength, kept.CreatedAt);
            }

            if (upload is null || stored is null)
            {
                return Failed(fileId, $"The uploaded file '{fileId}' was not found — it may have expired. Ask for the document again.");
            }

            fileName = string.IsNullOrWhiteSpace(args.GetText("file_name")) ? upload.Name : args.RequireText("file_name");
            mimeType = upload.MimeType;
            content = stored;
        }
        else
        {
            fileName = args.RequireText("file_name");
            string base64 = args.RequireText("file_base64");
            try
            {
                content = Convert.FromBase64String(base64);
            }
            catch (FormatException ex)
            {
                return Failed(fileName, $"'{fileName}' is not valid base64: {ex.Message}");
            }
        }

        services.PublishStatus($"Reading '{fileName}'...");

        // A photo of a document, or the pages of a PDF without text (a scan): read by the vision model, when one is connected.
        bool isImage = (mimeType is { Length: > 0 } type ? type : FileRef.GuessMimeType(fileName)).StartsWith("image/", StringComparison.OrdinalIgnoreCase);
        IReadOnlyList<ScannedPage> scanned = isImage
            ? [new ScannedPage(1, content, mimeType ?? FileRef.GuessMimeType(fileName))]
            : fileName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ? ScannedPages.Of(content) : [];

        DocumentExtractionResult result = isImage ? DocumentExtractionResult.Fail($"'{fileName}' is an image.") : await _dispatcher.ExtractAsync(new DocumentExtractionRequest(content, fileName), cancellationToken).ConfigureAwait(false);

        if (scanned.Count > 0)
        {
            var vision = ResourceResolver.TryResolveToolNode<ILlmProvider>(config, "llm_model", ResourcePortCategory.LlmModel);
            if (vision is null)
            {
                if (!result.Success)
                {
                    return Failed(fileName, $"'{fileName}' is {(isImage ? "a photo of a document" : "a scan")}: it holds no text to read. Connect a model that sees images to the Vision model port, and it reads it.");
                }
            }
            else
            {
                var (model, binding) = vision.Value;
                var transcribed = new System.Text.StringBuilder(result.Success ? result.Markdown ?? result.Text ?? string.Empty : string.Empty);
                foreach (var page in scanned)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    services.PublishStatus(isImage ? $"Reading '{fileName}' with the vision model..." : $"Reading page {page.Number} of '{fileName}' with the vision model...");
                    string read = await TranscribeAsync(model, binding, page, fileName, isImage, cancellationToken).ConfigureAwait(false);
                    if (transcribed.Length > 0)
                        transcribed.AppendLine().AppendLine();
                    if (!isImage && (scanned.Count > 1 || result.Success))
                        transcribed.Append("<!-- page ").Append(page.Number).AppendLine(" -->");
                    transcribed.Append(read.Trim());
                }

                string markdown = transcribed.ToString().Trim();
                services.PublishStatus($"Read '{fileName}' with the vision model ({scanned.Count} {(scanned.Count == 1 ? "image" : "pages")})");
                return ControlFlowResult.Branch(
                    "extracted",
                    new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["markdown"] = markdown,
                        ["text"] = PlainOf(markdown),
                        ["format"] = result.Success ? result.Format : "vision",
                        ["metadata"] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                        {
                            ["pages_read_by_model"] = scanned.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                            ["word_count"] = markdown.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        },
                        ["error"] = null,
                    }
                );
            }
        }

        if (!result.Success)
        {
            return Failed(fileName, result.Error ?? "Unknown extraction error.");
        }

        services.PublishStatus($"Read '{fileName}' as {result.Format} ({result.Metadata?.GetValueOrDefault("word_count") ?? "?"} words)");

        var outputs = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["markdown"] = result.Markdown,
            ["text"] = result.Text,
            ["format"] = result.Format,
            ["metadata"] = result.Metadata,
            ["error"] = null,
        };
        return ControlFlowResult.Branch("extracted", outputs);
    }

    /// <summary>What a page (or a photo of a document) says, as the vision model reads it: every word, as Markdown.</summary>
    private static async Task<string> TranscribeAsync(ILlmProvider model, ResourceBinding binding, ScannedPage page, string fileName, bool isImage, CancellationToken cancellationToken)
    {
        var image = ModelFiles.FitImage?.Invoke(page.Image) ?? new FittedImage(page.Image, page.MimeType);
        if (image.Bytes.LongLength > ModelFiles.MaxImageBytes || !ModelFiles.ReadTypes.Contains(image.MimeType))
            throw new InvalidOperationException($"{(isImage ? $"'{fileName}'" : $"Page {page.Number} of '{fileName}'")} is an image the models cannot read: send it as JPEG or PNG.");

        string what = isImage ? $"This image is a photo or a scan of a document ('{fileName}')." : $"This image is page {page.Number} of the scanned document '{fileName}'.";
        var messages = new List<LlmChatMessage>
        {
            new("system", "You transcribe documents. You write exactly what the document says, in its language, as Markdown: headings, paragraphs, lists and tables kept as they are laid out. You add nothing, you summarize nothing, you translate nothing. A word you cannot read is written [illegible]."),
            new("user", $"{what} Transcribe it as Markdown. Write only the transcription.", Images: [new ImageAttachment(Convert.ToBase64String(image.Bytes), image.MimeType)]),
        };

        var answer = await model.CompleteConversationAsync(binding, messages, null, new LlmConversationOptions(Temperature: 0), cancellationToken).ConfigureAwait(false);
        if (answer.IsFailure || answer.Value is null)
            throw new InvalidOperationException($"The vision model could not read {(isImage ? $"'{fileName}'" : $"page {page.Number} of '{fileName}'")}: {answer.Error ?? "no answer"}.");
        return answer.Value.Content ?? string.Empty;
    }

    // The Markdown without its marks, for counting words or searching.
    private static string PlainOf(string markdown) =>
        System.Text.RegularExpressions.Regex.Replace(System.Text.RegularExpressions.Regex.Replace(markdown, @"<!--.*?-->", string.Empty), @"[#*_`>|]+", string.Empty).Trim();

    private ControlFlowResult Failed(string fileName, string error)
    {
        var outputs = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["markdown"] = null,
            ["text"] = null,
            ["format"] = null,
            ["metadata"] = null,
            ["error"] = error,
        };
        return ControlFlowResult.Branch("failed", outputs);
    }
}
