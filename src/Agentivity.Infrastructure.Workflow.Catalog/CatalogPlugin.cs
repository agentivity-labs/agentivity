using Agentivity.Infrastructure.Plugins;
using Agentivity.Infrastructure.Workflow.Catalog.Endpoints;
using Agentivity.Infrastructure.Workflow.Catalog.Metadata;
using Agentivity.Infrastructure.Workflow.Catalog.Nodes.AI.Agents;
using Agentivity.Infrastructure.Workflow.Catalog.Nodes.AI.Embeddings;
using Agentivity.Infrastructure.Workflow.Catalog.Nodes.AI.Guardrails;
using Agentivity.Infrastructure.Workflow.Catalog.Nodes.AI.Interactions;
using Agentivity.Infrastructure.Workflow.Catalog.Nodes.AI.Knowledge;
using Agentivity.Infrastructure.Workflow.Catalog.Nodes.AI.Llm;
using Agentivity.Infrastructure.Workflow.Catalog.Nodes.AI.Media;
using Agentivity.Infrastructure.Workflow.Catalog.Nodes.AI.VectorStores;
using Agentivity.Infrastructure.Workflow.Catalog.Nodes.AI.Models;
using Agentivity.Infrastructure.Workflow.Catalog.Nodes.AI.Policies;
using Agentivity.Infrastructure.Workflow.Catalog.Nodes.AI.Rerank;
using Agentivity.Infrastructure.Workflow.Catalog.Nodes.AI.Sessions;
using Agentivity.Infrastructure.Workflow.Catalog.Nodes.AI.Tools;
using Agentivity.Infrastructure.Workflow.Catalog.Nodes.AI.Tools.Data;
using Agentivity.Infrastructure.Workflow.Catalog.Nodes.AI.Tools.Utils;
using Agentivity.Infrastructure.Workflow.Catalog.Nodes.AI.Tools.Web.Scrappers.Direct;
using Agentivity.Infrastructure.Workflow.Catalog.Nodes.AI.Tools.Web.Scrappers.Firecrawl;
using Agentivity.Infrastructure.Workflow.Catalog.Nodes.AI.Tools.Web.Scrappers.Jina;
using Agentivity.Infrastructure.Workflow.Catalog.Nodes.AI.Tools.Web.Search.SearXng;
using Agentivity.Infrastructure.Workflow.Catalog.Nodes.AI.Tools.Web.Search.SerpApi;
using Agentivity.Infrastructure.Workflow.Catalog.Nodes.AI.Tools.Web.Search.Tavily;
using Agentivity.Infrastructure.Workflow.Catalog.Nodes.App.CMS.Wordpress;
using Agentivity.Infrastructure.Workflow.Catalog.Nodes.Communication;
using Agentivity.Infrastructure.Workflow.Catalog.Nodes.Content;
using Agentivity.Infrastructure.Workflow.Catalog.Nodes.Content.Layout;
using Agentivity.Infrastructure.Workflow.Catalog.Nodes.Content.LayoutAdapters;
using Agentivity.Infrastructure.Workflow.Catalog.Nodes.Content.LayoutAdapters.Elementor;
using Agentivity.Infrastructure.Workflow.Catalog.Nodes.Core.Code;
using Agentivity.Infrastructure.Workflow.Catalog.Nodes.Core.Display;
using Agentivity.Infrastructure.Workflow.Catalog.Nodes.Core.Control;
using Agentivity.Infrastructure.Workflow.Catalog.Nodes.Core.Data;
using Agentivity.Infrastructure.Workflow.Catalog.Nodes.Core.File;
using Agentivity.Infrastructure.Workflow.Catalog.Nodes.Core.Image;
using Agentivity.Infrastructure.Workflow.Catalog.Nodes.Core.VariablesState;
using Agentivity.Infrastructure.Workflow.Catalog.Nodes.Interactions;
using Agentivity.Infrastructure.Workflow.Catalog.Nodes.Seo;
using Agentivity.Infrastructure.Workflow.Catalog.Nodes.Documents;
using Agentivity.Infrastructure.Workflow.Catalog.Nodes.AI.Tools.Documents;
using Agentivity.Infrastructure.Workflow.Catalog.Nodes.Storage;
using Agentivity.Infrastructure.Workflow.Catalog.Nodes.Web.Scrappers;
using Agentivity.Infrastructure.Workflow.Catalog.Nodes.Web.Search.SearXng;
using Agentivity.Infrastructure.Workflow.Catalog.Nodes.Web.Search.SerpApi;
using Agentivity.Infrastructure.Workflow.Catalog.Nodes.Web.Search.Tavily;
using Agentivity.Infrastructure.Workflows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog;

public sealed class CatalogPlugin : IWorkflowPlugin, IEndpointContributorProvider
{
    public string Id => "catalog";

    public string Name => "Agentivity Catalog";

    public string Version => "1.0.0";

    public string? Description => "Default built-in catalog plugin providing the standard nodes, services, metadata, and transport capabilities.";

    public void ConfigureServices(IServiceCollection services)
    {
        CatalogCategories.RegisterAll();
        OrchestrationCredentialsTemplates.RegisterAll();
        // The files given to a model (by an agent, a team, a step) are read with the readers of this catalog.
        Services.Documents.ModelFileReaders.Install();

        _ = services.AddSingleton<ElementorPresets>();
        _ = services.AddSingleton<Services.App.Connectors.ConnectorServices>();
        // Where agent conversation sessions live between calls of a node — never inside a node instance.
        services.TryAddSingleton<Agentivity.Infrastructure.Workflows.Resources.IAgentSessionStore, Agentivity.Infrastructure.Workflows.Resources.InMemoryAgentSessionStore>();
        // Connections and clients that are expensive to open and meant to be reused — owned by the application, not by a node.
        services.TryAddSingleton<Services.AI.BedrockClientCache>();
        _ = services.AddSingleton<Services.AI.LocalEmbeddingService>();
        // Loaded once the platform listens, never before: the start does not wait for the model.
        _ = services.AddHostedService<Services.AI.LocalEmbeddingWarmUp>();
        // The Knowledge Bases: their vectors (the same local model) and the types of data source they read.
        _ = services.AddSingleton<Agentivity.Infrastructure.Core.Llm.Knowledge.ITextEmbedder>(sp => sp.GetRequiredService<Services.AI.LocalEmbeddingService>());
        _ = services.AddSingleton<Agentivity.Infrastructure.KnowledgeBases.Sources.IKnowledgeSourceType, KnowledgeSources.FilesKnowledgeSource>();
        _ = services.AddSingleton<Agentivity.Infrastructure.KnowledgeBases.Sources.IKnowledgeSourceType, KnowledgeSources.WebPagesKnowledgeSource>();
        _ = services.AddSingleton<Agentivity.Infrastructure.KnowledgeBases.Sources.IKnowledgeSourceType, KnowledgeSources.SitemapKnowledgeSource>();
        _ = services.AddSingleton<Agentivity.Infrastructure.KnowledgeBases.Sources.IKnowledgeSourceType, KnowledgeSources.RssKnowledgeSource>();
        _ = services.AddSingleton<Agentivity.Infrastructure.KnowledgeBases.Sources.IKnowledgeSourceType, KnowledgeSources.ApiKnowledgeSource>();
        _ = services.AddSingleton<Agentivity.Infrastructure.KnowledgeBases.Sources.IKnowledgeSourceType, KnowledgeSources.PostgresKnowledgeSource>();
        _ = services.AddSingleton<Agentivity.Infrastructure.KnowledgeBases.Sources.IKnowledgeSourceType, KnowledgeSources.SqliteKnowledgeSource>();
        _ = services.AddSingleton<Agentivity.Infrastructure.KnowledgeBases.Sources.IKnowledgeSourceType, KnowledgeSources.TextKnowledgeSource>();
        _ = services.AddSingleton(sp => new Services.AI.SpeechToTextService(
            sp.GetRequiredService<Workflow.Services.CredentialsManagement.CredentialsService>(),
            sp.GetRequiredService<IHttpClientFactory>(),
            sp.GetRequiredService<ILogger<Services.AI.SpeechToTextService>>()));
    }

    public IEnumerable<Type> GetNodeTypes()
    {
        return
        [
            typeof(OpenAiModelNode),
            typeof(AnthropicModelNode),
            typeof(GeminiModelNode),
            typeof(DeepSeekModelNode),
            typeof(OpenRouterModelNode),
            typeof(XAiModelNode),
            typeof(BedrockModelNode),
            typeof(InMemoryVectorStoreNode),
            typeof(QdrantVectorStoreNode),
            typeof(PineconeVectorStoreNode),
            typeof(PgVectorStoreNode),
            typeof(VectorStoreStepNode),
            typeof(EmbeddingsLocalNode),
            typeof(EmbeddingsOpenAiNode),
            typeof(ImageGenModelNode),
            typeof(RecraftModelNode),
            typeof(StorageFileNode),
            typeof(StorageSupabaseNode),
            typeof(StorageReadNode),
            typeof(StorageWriteNode),
            typeof(StorageDeleteNode),
            typeof(DocumentExtractTextNode),
            typeof(CreatePdfNode),
            typeof(WordPressPublishMediaNode),
            typeof(WordPressPublishNode),
            typeof(Nodes.App.Connectors.SlackConnectorNode),
            typeof(Nodes.App.Connectors.HubSpotConnectorNode),
            typeof(Nodes.App.Connectors.NotionConnectorNode),
            typeof(Nodes.App.Connectors.HubSpotConnectorToolNode),
            typeof(Nodes.App.Connectors.NotionConnectorToolNode),
            typeof(Nodes.App.Connectors.GoogleSheetsConnectorNode),
            typeof(Nodes.App.Connectors.GoogleCalendarConnectorNode),
            typeof(Nodes.App.Connectors.GoogleSheetsConnectorToolNode),
            typeof(Nodes.App.Connectors.GoogleCalendarConnectorToolNode),
            typeof(Nodes.App.Connectors.GoogleDocsConnectorNode),
            typeof(Nodes.App.Connectors.GoogleDocsConnectorToolNode),
            typeof(Nodes.App.Connectors.GoogleDriveConnectorNode),
            typeof(Nodes.App.Connectors.GoogleDriveConnectorToolNode),
            typeof(Nodes.App.Connectors.GoogleSlidesConnectorNode),
            typeof(Nodes.App.Connectors.GoogleSlidesConnectorToolNode),
            typeof(Nodes.App.Connectors.GoogleFormsConnectorNode),
            typeof(Nodes.App.Connectors.GoogleFormsConnectorToolNode),
            typeof(Nodes.App.Connectors.GoogleContactsConnectorNode),
            typeof(Nodes.App.Connectors.GoogleContactsConnectorToolNode),
            typeof(Nodes.App.Connectors.GoogleTasksConnectorNode),
            typeof(Nodes.App.Connectors.GoogleTasksConnectorToolNode),
            typeof(Nodes.App.Connectors.TelegramConnectorNode),
            typeof(Nodes.App.Connectors.TelegramConnectorToolNode),
            typeof(Nodes.App.Connectors.DiscordConnectorNode),
            typeof(Nodes.App.Connectors.DiscordConnectorToolNode),
            typeof(Nodes.App.Connectors.AirtableConnectorNode),
            typeof(Nodes.App.Connectors.AirtableConnectorToolNode),
            typeof(Nodes.App.Connectors.StripeConnectorNode),
            typeof(Nodes.App.Connectors.StripeConnectorToolNode),
            typeof(Nodes.App.Connectors.BrevoConnectorNode),
            typeof(Nodes.App.Connectors.BrevoConnectorToolNode),
            typeof(Nodes.App.Connectors.ResendConnectorNode),
            typeof(Nodes.App.Connectors.ResendConnectorToolNode),
            typeof(Nodes.App.Connectors.MailerLiteConnectorNode),
            typeof(Nodes.App.Connectors.MailerLiteConnectorToolNode),
            typeof(Nodes.App.Connectors.MailchimpConnectorNode),
            typeof(Nodes.App.Connectors.MailchimpConnectorToolNode),
            typeof(Nodes.App.Connectors.GitHubConnectorNode),
            typeof(Nodes.App.Connectors.GitHubConnectorToolNode),
            typeof(Nodes.App.Connectors.LinearConnectorNode),
            typeof(Nodes.App.Connectors.LinearConnectorToolNode),
            typeof(Nodes.App.Connectors.TrelloConnectorNode),
            typeof(Nodes.App.Connectors.TrelloConnectorToolNode),
            typeof(Nodes.App.Connectors.JiraConnectorNode),
            typeof(Nodes.App.Connectors.JiraConnectorToolNode),
            typeof(Nodes.App.Connectors.PipedriveConnectorNode),
            typeof(Nodes.App.Connectors.PipedriveConnectorToolNode),
            typeof(Nodes.App.Connectors.TypeformConnectorNode),
            typeof(Nodes.App.Connectors.TypeformConnectorToolNode),
            typeof(Nodes.App.Connectors.TallyConnectorNode),
            typeof(Nodes.App.Connectors.TallyConnectorToolNode),
            typeof(Nodes.App.Connectors.CalendlyConnectorNode),
            typeof(Nodes.App.Connectors.CalendlyConnectorToolNode),
            typeof(Nodes.App.Connectors.CalComConnectorNode),
            typeof(Nodes.App.Connectors.CalComConnectorToolNode),
            typeof(Nodes.App.Connectors.AsanaConnectorNode),
            typeof(Nodes.App.Connectors.AsanaConnectorToolNode),
            typeof(Nodes.App.Connectors.ClickUpConnectorNode),
            typeof(Nodes.App.Connectors.ClickUpConnectorToolNode),
            typeof(Nodes.App.Connectors.TodoistConnectorNode),
            typeof(Nodes.App.Connectors.TodoistConnectorToolNode),
            typeof(Nodes.App.Connectors.AttioConnectorNode),
            typeof(Nodes.App.Connectors.AttioConnectorToolNode),
            typeof(Nodes.App.Connectors.PostHogConnectorNode),
            typeof(Nodes.App.Connectors.PostHogConnectorToolNode),
            typeof(Nodes.App.Connectors.MixpanelConnectorNode),
            typeof(Nodes.App.Connectors.MixpanelConnectorToolNode),
            typeof(Nodes.App.Connectors.PlausibleConnectorNode),
            typeof(Nodes.App.Connectors.PlausibleConnectorToolNode),
            typeof(Nodes.App.Connectors.AmplitudeConnectorNode),
            typeof(Nodes.App.Connectors.AmplitudeConnectorToolNode),
            typeof(Nodes.App.Connectors.UmamiConnectorNode),
            typeof(Nodes.App.Connectors.UmamiConnectorToolNode),
            typeof(Nodes.App.Connectors.AcuityConnectorNode),
            typeof(Nodes.App.Connectors.AcuityConnectorToolNode),
            typeof(Nodes.App.Connectors.SimplyBookConnectorNode),
            typeof(Nodes.App.Connectors.SimplyBookConnectorToolNode),
            typeof(Nodes.App.Connectors.SetmoreConnectorNode),
            typeof(Nodes.App.Connectors.SetmoreConnectorToolNode),
            typeof(Nodes.App.Connectors.YouCanBookMeConnectorNode),
            typeof(Nodes.App.Connectors.YouCanBookMeConnectorToolNode),
            typeof(Nodes.App.Connectors.ZohoBookingsConnectorNode),
            typeof(Nodes.App.Connectors.ZohoBookingsConnectorToolNode),
            typeof(Nodes.App.Connectors.PrestaShopConnectorNode),
            typeof(Nodes.App.Connectors.PrestaShopConnectorToolNode),
            typeof(Nodes.App.Connectors.BigCommerceConnectorNode),
            typeof(Nodes.App.Connectors.BigCommerceConnectorToolNode),
            typeof(Nodes.App.Connectors.PolarConnectorNode),
            typeof(Nodes.App.Connectors.PolarConnectorToolNode),
            typeof(Nodes.App.Connectors.PaddleConnectorNode),
            typeof(Nodes.App.Connectors.PaddleConnectorToolNode),
            typeof(Nodes.App.Connectors.GumroadConnectorNode),
            typeof(Nodes.App.Connectors.GumroadConnectorToolNode),
            typeof(Nodes.App.Connectors.BlueskyConnectorNode),
            typeof(Nodes.App.Connectors.BlueskyConnectorToolNode),
            typeof(Nodes.App.Connectors.MastodonConnectorNode),
            typeof(Nodes.App.Connectors.MastodonConnectorToolNode),
            typeof(Nodes.App.Connectors.LinkedInConnectorNode),
            typeof(Nodes.App.Connectors.LinkedInConnectorToolNode),
            typeof(Nodes.App.Connectors.YouTubeConnectorNode),
            typeof(Nodes.App.Connectors.YouTubeConnectorToolNode),
            typeof(Nodes.App.Connectors.GhostConnectorNode),
            typeof(Nodes.App.Connectors.GhostConnectorToolNode),
            typeof(Nodes.App.Connectors.FacebookPagesConnectorNode),
            typeof(Nodes.App.Connectors.FacebookPagesConnectorToolNode),
            typeof(Nodes.App.Connectors.InstagramConnectorNode),
            typeof(Nodes.App.Connectors.InstagramConnectorToolNode),
            typeof(Nodes.App.Connectors.ThreadsConnectorNode),
            typeof(Nodes.App.Connectors.ThreadsConnectorToolNode),
            typeof(Nodes.App.Connectors.SupabaseConnectorNode),
            typeof(Nodes.App.Connectors.SupabaseConnectorToolNode),
            typeof(Nodes.App.Connectors.BaserowConnectorNode),
            typeof(Nodes.App.Connectors.BaserowConnectorToolNode),
            typeof(Nodes.App.Connectors.NocoDbConnectorNode),
            typeof(Nodes.App.Connectors.NocoDbConnectorToolNode),
            typeof(Nodes.App.Connectors.CodaConnectorNode),
            typeof(Nodes.App.Connectors.CodaConnectorToolNode),
            typeof(Nodes.App.Connectors.SmartSuiteConnectorNode),
            typeof(Nodes.App.Connectors.SmartSuiteConnectorToolNode),
            typeof(Nodes.App.Connectors.YousignConnectorNode),
            typeof(Nodes.App.Connectors.YousignConnectorToolNode),
            typeof(Nodes.App.Connectors.DocuSignConnectorNode),
            typeof(Nodes.App.Connectors.DocuSignConnectorToolNode),
            typeof(Nodes.App.Connectors.PandaDocConnectorNode),
            typeof(Nodes.App.Connectors.PandaDocConnectorToolNode),
            typeof(Nodes.App.Connectors.SellsyConnectorNode),
            typeof(Nodes.App.Connectors.SellsyConnectorToolNode),
            typeof(Nodes.App.Connectors.AxonautConnectorNode),
            typeof(Nodes.App.Connectors.AxonautConnectorToolNode),
            typeof(Nodes.App.Connectors.HelpScoutConnectorNode),
            typeof(Nodes.App.Connectors.HelpScoutConnectorToolNode),
            typeof(Nodes.App.Connectors.CrispConnectorNode),
            typeof(Nodes.App.Connectors.CrispConnectorToolNode),
            typeof(Nodes.App.Connectors.GorgiasConnectorNode),
            typeof(Nodes.App.Connectors.GorgiasConnectorToolNode),
            typeof(Nodes.App.Connectors.FrontConnectorNode),
            typeof(Nodes.App.Connectors.FrontConnectorToolNode),
            typeof(Nodes.App.Connectors.LiveChatConnectorNode),
            typeof(Nodes.App.Connectors.LiveChatConnectorToolNode),
            typeof(Nodes.App.Connectors.GitLabConnectorNode),
            typeof(Nodes.App.Connectors.GitLabConnectorToolNode),
            typeof(Nodes.App.Connectors.SentryConnectorNode),
            typeof(Nodes.App.Connectors.SentryConnectorToolNode),
            typeof(Nodes.App.Connectors.VercelConnectorNode),
            typeof(Nodes.App.Connectors.VercelConnectorToolNode),
            typeof(Nodes.App.Connectors.PagerDutyConnectorNode),
            typeof(Nodes.App.Connectors.PagerDutyConnectorToolNode),
            typeof(Nodes.App.Connectors.BitbucketConnectorNode),
            typeof(Nodes.App.Connectors.BitbucketConnectorToolNode),
            typeof(Nodes.App.Connectors.LuccaConnectorNode),
            typeof(Nodes.App.Connectors.LuccaConnectorToolNode),
            typeof(Nodes.App.Connectors.BambooHrConnectorNode),
            typeof(Nodes.App.Connectors.BambooHrConnectorToolNode),
            typeof(Nodes.App.Connectors.PersonioConnectorNode),
            typeof(Nodes.App.Connectors.PersonioConnectorToolNode),
            typeof(Nodes.App.Connectors.GreenhouseConnectorNode),
            typeof(Nodes.App.Connectors.GreenhouseConnectorToolNode),
            typeof(Nodes.App.Connectors.WorkableConnectorNode),
            typeof(Nodes.App.Connectors.WorkableConnectorToolNode),
            typeof(Nodes.App.Connectors.ZohoCrmConnectorNode),
            typeof(Nodes.App.Connectors.ZohoCrmConnectorToolNode),
            typeof(Nodes.App.Connectors.CloseConnectorNode),
            typeof(Nodes.App.Connectors.CloseConnectorToolNode),
            typeof(Nodes.App.Connectors.CopperConnectorNode),
            typeof(Nodes.App.Connectors.CopperConnectorToolNode),
            typeof(Nodes.App.Connectors.FolkConnectorNode),
            typeof(Nodes.App.Connectors.FolkConnectorToolNode),
            typeof(Nodes.App.Connectors.LemlistConnectorNode),
            typeof(Nodes.App.Connectors.LemlistConnectorToolNode),
            typeof(Nodes.App.Connectors.ZoomConnectorNode),
            typeof(Nodes.App.Connectors.ZoomConnectorToolNode),
            typeof(Nodes.App.Connectors.DropboxConnectorNode),
            typeof(Nodes.App.Connectors.DropboxConnectorToolNode),
            typeof(Nodes.App.Connectors.BoxConnectorNode),
            typeof(Nodes.App.Connectors.BoxConnectorToolNode),
            typeof(Nodes.App.Connectors.MiroConnectorNode),
            typeof(Nodes.App.Connectors.MiroConnectorToolNode),
            typeof(Nodes.App.Connectors.MollieConnectorNode),
            typeof(Nodes.App.Connectors.MollieConnectorToolNode),
            typeof(Nodes.App.Connectors.PayPalConnectorNode),
            typeof(Nodes.App.Connectors.PayPalConnectorToolNode),
            typeof(Nodes.App.Connectors.PennylaneConnectorNode),
            typeof(Nodes.App.Connectors.PennylaneConnectorToolNode),
            typeof(Nodes.App.Connectors.QontoConnectorNode),
            typeof(Nodes.App.Connectors.QontoConnectorToolNode),
            typeof(Nodes.App.Connectors.TwilioConnectorNode),
            typeof(Nodes.App.Connectors.TwilioConnectorToolNode),
            typeof(Nodes.App.Connectors.WhatsAppConnectorNode),
            typeof(Nodes.App.Connectors.WhatsAppConnectorToolNode),
            typeof(Nodes.App.Connectors.SendGridConnectorNode),
            typeof(Nodes.App.Connectors.SendGridConnectorToolNode),
            typeof(Nodes.App.Connectors.PostmarkConnectorNode),
            typeof(Nodes.App.Connectors.PostmarkConnectorToolNode),
            typeof(Nodes.App.Connectors.MailgunConnectorNode),
            typeof(Nodes.App.Connectors.MailgunConnectorToolNode),
            typeof(Nodes.App.Connectors.WooCommerceConnectorNode),
            typeof(Nodes.App.Connectors.WooCommerceConnectorToolNode),
            typeof(Nodes.App.Connectors.KlaviyoConnectorNode),
            typeof(Nodes.App.Connectors.KlaviyoConnectorToolNode),
            typeof(Nodes.App.Connectors.ActiveCampaignConnectorNode),
            typeof(Nodes.App.Connectors.ActiveCampaignConnectorToolNode),
            typeof(Nodes.App.Connectors.WebflowConnectorNode),
            typeof(Nodes.App.Connectors.WebflowConnectorToolNode),
            typeof(Nodes.App.Connectors.ContentfulConnectorNode),
            typeof(Nodes.App.Connectors.ContentfulConnectorToolNode),
            typeof(Nodes.App.Connectors.ZendeskConnectorNode),
            typeof(Nodes.App.Connectors.ZendeskConnectorToolNode),
            typeof(Nodes.App.Connectors.FreshdeskConnectorNode),
            typeof(Nodes.App.Connectors.FreshdeskConnectorToolNode),
            typeof(Nodes.App.Connectors.IntercomConnectorNode),
            typeof(Nodes.App.Connectors.IntercomConnectorToolNode),
            typeof(Nodes.App.Connectors.MondayConnectorNode),
            typeof(Nodes.App.Connectors.MondayConnectorToolNode),
            typeof(Nodes.App.Connectors.ShopifyConnectorNode),
            typeof(Nodes.App.Connectors.ShopifyConnectorToolNode),
            typeof(CoreForEachNode),
            typeof(CoreIfNode),
            typeof(CoreSwitchNode),
            typeof(CoreFirstOfNode),
            typeof(FileExistsNode),
            typeof(FileIsFreshNode),
            typeof(CoreMergeNode),
            typeof(CoreCollectNode),
            typeof(CoreDataTableNode),
            typeof(WorkspaceDataTableNode),
            typeof(CoreSetNode),
            typeof(JSNode),
            typeof(ConsoleDisplayNode),
            typeof(ImageDisplayNode),
            typeof(AudioDisplayNode),
            typeof(ImageEditNode),
            typeof(ImageFitNode),
            typeof(ImageCropNode),
            typeof(ImageTextNode),
            typeof(ImageOverlayNode),
            typeof(ImageAdjustNode),
            typeof(ImageFrameNode),
            typeof(ImageTransformNode),
            typeof(WorkflowCallNode),
            typeof(LayoutAddBlockNode),
            typeof(LayoutRemoveBlockNode),
            typeof(LayoutMoveBlockNode),
            typeof(LayoutReplaceBlockNode),
            typeof(AiNode),
            typeof(AgentCallNode),
            typeof(TeamNode),
            typeof(LlmPromptNode),
            typeof(RerankCohereNode),
            typeof(KnowledgeBaseNode),
            typeof(AIAgentDateTimeToolNode),
            typeof(AIAgentCalculatorToolNode),
            typeof(AIAgentDataTableToolNode),
            typeof(AIAgentEmailToolNode),
            typeof(AIAgentWorkflowToolNode),
            typeof(AIAgentVectorStoreToolNode),
            typeof(AIAgentReadDocumentToolNode),
            typeof(AIAgentCreatePdfToolNode),
            typeof(AIAgentHttpRequestToolNode),
            typeof(CodeToolNode),
            typeof(AIAgentWeatherToolNode),
            typeof(AIAgentDirectWebScraperToolNode),
            typeof(AIAgentJinaWebScraperToolNode),
            typeof(AIAgentFirecrawlWebScraperToolNode),
            typeof(AIAgentTavilyWebSearchToolNode),
            typeof(AIAgentSerpApiWebSearchToolNode),
            typeof(AIAgentSearXngWebSearchToolNode),
            typeof(AIAgentSessionInMemoryNode),
            typeof(AIAgentSessionFileNode),
            typeof(AgentGuardrailNode),
            typeof(ModerationGuardrailNode),
            typeof(AgentPolicyNode),
            typeof(McpServerNode),
            typeof(AIImageGenNode),
            typeof(SpeechToTextNode),
            typeof(TextToSpeechNode),
            typeof(SitemapAnalyzerNode),
            typeof(SitemapStructureNode),
            typeof(InternalLinkSuggesterNode),
            typeof(ContentGeneratorNode),
            typeof(DslToMarkdownNode),
            typeof(DslToHtmlNode),
            typeof(DslToEmailHtmlNode),
            typeof(DslToElementorNode),
            typeof(DirectScraperNode),
            typeof(WebScrapeNode),
            typeof(Agentivity.Infrastructure.Workflow.Catalog.Nodes.Web.Http.HttpRequestNode),
            typeof(FirecrawlScraperNode),
            typeof(JinaScraperNode),
            typeof(TavilyWebSearchNode),
            typeof(SerpApiWebSearchNode),
            typeof(SearXngWebSearchNode),
            typeof(HumanInteractionNode),
            typeof(FormInteractionNode),
            typeof(CardInteractionNode),
            typeof(ChatChannelNode),
            typeof(AssistantChannelNode),
            // Not offered: a form is asked in the chat (interaction.form on the Chat Channel); the Forms channel and its tab are set aside for now.
            typeof(SlackChannelNode),
            typeof(EmailChannelNode),
            typeof(EmailNode),
            typeof(EmailReadNode),
            typeof(EmailGetNode),
            typeof(EmailUpdateNode),
        ];
    }

    public IEnumerable<Type> GetEndpointContributorTypes()
    {
        return [typeof(SlackInteractionEndpointContributor), typeof(NodeReconfigureEndpointContributor)];
    }
}
