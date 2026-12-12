using Agentivity.Domain.Workflow;
using Agentivity.Infrastructure.Arguments;
using Agentivity.Infrastructure.Workflow.Catalog.Services.Documents.Pdf;
using Agentivity.Infrastructure.Workflows;
using Agentivity.Infrastructure.Workflows.Nodes;

namespace Agentivity.Infrastructure.Workflow.Catalog.Nodes.Documents;

/// <summary>
/// Makes a PDF from a text in Markdown (or simple HTML): a title, headings, lists, tables, the photos it names, a logo and the brand's
/// color. The PDF is kept among the files of the workspace, as long as the execution: a step after it sends it (an e-mail's
/// attachments), shows it, or uploads it.
/// </summary>
public sealed class CreatePdfNode : ToolNode
{
    public CreatePdfNode()
        : base("document.create_pdf")
    {
        DefineMetadata(
            "Create PDF",
            "Makes a PDF from a text in Markdown or simple HTML: a title, headings, lists, tables, the images it names, a logo at the top of each page and the brand's color. Gives the PDF as a file.",
            "documents",
            whenToUse: "To turn a report, a quote, minutes or an inspection written by an AI step into a PDF to send (Send Email's attachments), to keep or to upload. Images are named in the text by the id or the name of a file: ![Kitchen](IMG_2041.jpg).",
            example: "title: Inspection of 12 rue des Lilas, content: {{write.text}}, images: {{start.photos}}, logo: {{start.logo}}, accent_color: #1e3a8a"
        );
        DefineEffects(NodeEffects.None);

        DefineInputPort("in", "In", "Entry point", maxConnections: 1);
        DefineOutputPort("out", "Out", "Default output port");

        DefineInput("title", ArgumentType.Text, "The title, at the top of the first page", "", ui: new ArgumentUiMetadata { Group = "Content", Order = 10 }, required: false);
        DefineInput(
            "content",
            ArgumentType.Text,
            "The text, in Markdown (or simple HTML): headings, bold, lists, tables, and images by the id or the name of a file: ![Kitchen](IMG_2041.jpg)",
            "",
            ui: new ArgumentUiMetadata
            {
                Group = "Content",
                Order = 20,
                Multiline = true,
                Rows = 10,
            },
            required: true
        );
        DefineInput("images", ArgumentType.FilesRef, "Images the text can show (photos…): those it names are placed there, the others at the end, each under its name", ui: new ArgumentUiMetadata { Group = "Content", Order = 30 }, required: false);
        DefineInput("logo", ArgumentType.FileRef, "A logo, at the top of each page", ui: new ArgumentUiMetadata { Group = "Brand", Order = 40 }, required: false);
        DefineInput("accent_color", ArgumentType.Text, "The brand's color, for the title, the headings and the tables: #1e3a8a", "", ui: new ArgumentUiMetadata { Group = "Brand", Order = 42, Placeholder = "#1e3a8a" }, required: false);
        DefineInput("footer", ArgumentType.Text, "A line at the bottom of each page, beside the page number", "", ui: new ArgumentUiMetadata { Group = "Brand", Order = 44 }, required: false);
        DefineChoice("page_size", [("A4", "A4"), ("Letter", "Letter"), ("Legal", "Legal"), ("A5", "A5"), ("A3", "A3")], "The size of the pages", "A4", ui: new ArgumentUiMetadata { Group = "File", Order = 50 }, required: false);
        DefineInput("file_name", ArgumentType.Text, "The name of the file; the title when empty", "", ui: new ArgumentUiMetadata { Group = "File", Order = 52, Placeholder = "inspection-report.pdf" }, required: false);

        DefineOutput("file", ArgumentType.FileRef, "The PDF, as a file of the workspace (for Send Email's attachments, an upload…)");
        DefineOutput("file_id", ArgumentType.Text, "Its id");
        DefineOutput("name", ArgumentType.Text, "Its name");
        DefineOutput("pages", ArgumentType.Number, "How many pages it has");

        DefineIcon(NodeIcon.Material(0xe415, "#dc2626"));
    }

    public override async ValueTask<NodeResult> ExecuteAsync(NodeConfig config, WorkflowRunServices services, CancellationToken cancellationToken = default)
    {
        ArgumentInputValues args = GetInputs(config);
        services.PublishStatus("Making the PDF...");

        MadePdf made = await PdfMaker
            .MakeAsync(
                new PdfInputs(
                    Title: args.GetText("title"),
                    Content: args.GetText("content") ?? string.Empty,
                    Images: args.GetRaw("images"),
                    Logo: args.GetRaw("logo"),
                    AccentColor: args.GetText("accent_color"),
                    PageSize: args.GetText("page_size"),
                    Footer: args.GetText("footer"),
                    FileName: args.GetText("file_name")
                ),
                services.ExecutionId,
                null,
                cancellationToken
            )
            .ConfigureAwait(false);

        services.PublishStatus($"PDF made: {made.Pages} page{(made.Pages == 1 ? "" : "s")}");
        return NodeResult.Create().AddFileRef("file", made.File).AddText("file_id", made.File.Id).AddText("name", made.File.Name).AddNumber("pages", made.Pages);
    }
}
