using Agentivity.Infrastructure.Workflow.Catalog.Services.Communication;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>The applications with a connector: how a connection or a live list finds its description.</summary>
public static class ConnectorCatalog
{
    // Google Calendar before Google Sheets: the test of a Google connection is Calendar's (Sheets has no call without a spreadsheet).
    public static IReadOnlyList<ConnectorDefinition> All { get; } = [SlackOperations.Definition, HubSpotOperations.Definition, NotionOperations.Definition, RecraftOperations.Definition, GoogleCalendarOperations.Definition, GoogleSheetsOperations.Definition, GoogleDocsOperations.Definition, GoogleDriveOperations.Definition, GoogleSlidesOperations.Definition, GoogleFormsOperations.Definition, GoogleContactsOperations.Definition, GoogleTasksOperations.Definition, TelegramOperations.Definition, DiscordOperations.Definition, AirtableOperations.Definition, StripeOperations.Definition, BrevoOperations.Definition, ResendOperations.Definition, MailerLiteOperations.Definition, MailchimpOperations.Definition, GitHubOperations.Definition, LinearOperations.Definition, TrelloOperations.Definition, JiraOperations.Definition, PipedriveOperations.Definition, TypeformOperations.Definition, TallyOperations.Definition, CalendlyOperations.Definition, CalComOperations.Definition, AsanaOperations.Definition, ClickUpOperations.Definition, TodoistOperations.Definition, AttioOperations.Definition, ZendeskOperations.Definition, FreshdeskOperations.Definition, IntercomOperations.Definition, MondayOperations.Definition, ShopifyOperations.Definition, WooCommerceOperations.Definition, KlaviyoOperations.Definition, ActiveCampaignOperations.Definition, WebflowOperations.Definition, ContentfulOperations.Definition, TwilioOperations.Definition, WhatsAppOperations.Definition, SendGridOperations.Definition, PostmarkOperations.Definition, MailgunOperations.Definition, MollieOperations.Definition, PayPalOperations.Definition, PennylaneOperations.Definition, QontoOperations.Definition, ZoomOperations.Definition, DropboxOperations.Definition, BoxOperations.Definition, MiroOperations.Definition, ZohoCrmOperations.Definition, CloseOperations.Definition, CopperOperations.Definition, FolkOperations.Definition, LemlistOperations.Definition, LuccaOperations.Definition, BambooHrOperations.Definition, PersonioOperations.Definition, GreenhouseOperations.Definition, WorkableOperations.Definition, GitLabOperations.Definition, SentryOperations.Definition, VercelOperations.Definition, PagerDutyOperations.Definition, BitbucketOperations.Definition, HelpScoutOperations.Definition, CrispOperations.Definition, GorgiasOperations.Definition, FrontOperations.Definition, LiveChatOperations.Definition, YousignOperations.Definition, DocuSignOperations.Definition, PandaDocOperations.Definition, SellsyOperations.Definition, AxonautOperations.Definition, SupabaseOperations.Definition, BaserowOperations.Definition, NocoDbOperations.Definition, CodaOperations.Definition, SmartSuiteOperations.Definition, PostHogOperations.Definition, MixpanelOperations.Definition, PlausibleOperations.Definition, AmplitudeOperations.Definition, UmamiOperations.Definition, AcuityOperations.Definition, SimplyBookOperations.Definition, SetmoreOperations.Definition, YouCanBookMeOperations.Definition, ZohoBookingsOperations.Definition, PrestaShopOperations.Definition, BigCommerceOperations.Definition, PolarOperations.Definition, PaddleOperations.Definition, GumroadOperations.Definition, BlueskyOperations.Definition, MastodonOperations.Definition, LinkedInOperations.Definition, YouTubeOperations.Definition, GhostOperations.Definition, FacebookPagesOperations.Definition, InstagramOperations.Definition, ThreadsOperations.Definition];

    public static ConnectorDefinition? ById(string? id) => All.FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));

    public static ConnectorDefinition? ForTemplate(string? templateId) => All.FirstOrDefault(c => string.Equals(c.CredentialsTemplateId, templateId, StringComparison.OrdinalIgnoreCase));
}

/// <summary>The live list of the models a language-model connection can use, as the test of the connection lists them.</summary>
public static class ConnectionModelsList
{
    public const string Connector = "connection";
    public const string List = "models";
    public const string Id = $"{Connector}/{List}";
}

/// <summary>Builds the service of an application, for the routes that work from a connection rather than from a step.</summary>
public sealed class ConnectorServices(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, IConfiguration configuration, ILoggerFactory loggerFactory)
{
    public ConnectorService For(ConnectorDefinition connector)
    {
        ILogger logger = loggerFactory.CreateLogger<ConnectorServices>();
        return connector.Id switch
        {
            "slack" => new SlackService(credentialsService, httpClientFactory, logger, configuration),
            "hubspot" => new HubSpotService(credentialsService, httpClientFactory, logger, configuration),
            "notion" => new NotionService(credentialsService, httpClientFactory, logger, configuration),
            "recraft" => new RecraftService(credentialsService, httpClientFactory, logger, configuration),
            "google_sheets" => new GoogleSheetsService(credentialsService, httpClientFactory, logger, configuration),
            "google_calendar" => new GoogleCalendarService(credentialsService, httpClientFactory, logger, configuration),
            "google_docs" => new GoogleDocsService(credentialsService, httpClientFactory, logger, configuration),
            "google_drive" => new GoogleDriveService(credentialsService, httpClientFactory, logger, configuration),
            "google_slides" => new GoogleSlidesService(credentialsService, httpClientFactory, logger, configuration),
            "google_forms" => new GoogleFormsService(credentialsService, httpClientFactory, logger, configuration),
            "google_contacts" => new GoogleContactsService(credentialsService, httpClientFactory, logger, configuration),
            "google_tasks" => new GoogleTasksService(credentialsService, httpClientFactory, logger, configuration),
            "telegram" => new TelegramService(credentialsService, httpClientFactory, logger, configuration),
            "discord" => new DiscordService(credentialsService, httpClientFactory, logger, configuration),
            "airtable" => new AirtableService(credentialsService, httpClientFactory, logger, configuration),
            "stripe" => new StripeService(credentialsService, httpClientFactory, logger, configuration),
            "brevo" => new BrevoService(credentialsService, httpClientFactory, logger, configuration),
            "resend" => new ResendService(credentialsService, httpClientFactory, logger, configuration),
            "mailerlite" => new MailerLiteService(credentialsService, httpClientFactory, logger, configuration),
            "mailchimp" => new MailchimpService(credentialsService, httpClientFactory, logger, configuration),
            "github" => new GitHubService(credentialsService, httpClientFactory, logger, configuration),
            "linear" => new LinearService(credentialsService, httpClientFactory, logger, configuration),
            "trello" => new TrelloService(credentialsService, httpClientFactory, logger, configuration),
            "jira" => new JiraService(credentialsService, httpClientFactory, logger, configuration),
            "pipedrive" => new PipedriveService(credentialsService, httpClientFactory, logger, configuration),
            "typeform" => new TypeformService(credentialsService, httpClientFactory, logger, configuration),
            "tally" => new TallyService(credentialsService, httpClientFactory, logger, configuration),
            "calendly" => new CalendlyService(credentialsService, httpClientFactory, logger, configuration),
            "calcom" => new CalComService(credentialsService, httpClientFactory, logger, configuration),
            "asana" => new AsanaService(credentialsService, httpClientFactory, logger, configuration),
            "clickup" => new ClickUpService(credentialsService, httpClientFactory, logger, configuration),
            "todoist" => new TodoistService(credentialsService, httpClientFactory, logger, configuration),
            "attio" => new AttioService(credentialsService, httpClientFactory, logger, configuration),
            "posthog" => new PostHogService(credentialsService, httpClientFactory, logger, configuration),
            "mixpanel" => new MixpanelService(credentialsService, httpClientFactory, logger, configuration),
            "plausible" => new PlausibleService(credentialsService, httpClientFactory, logger, configuration),
            "amplitude" => new AmplitudeService(credentialsService, httpClientFactory, logger, configuration),
            "umami" => new UmamiService(credentialsService, httpClientFactory, logger, configuration),
            "acuity" => new AcuityService(credentialsService, httpClientFactory, logger, configuration),
            "simplybook" => new SimplyBookService(credentialsService, httpClientFactory, logger, configuration),
            "setmore" => new SetmoreService(credentialsService, httpClientFactory, logger, configuration),
            "youcanbookme" => new YouCanBookMeService(credentialsService, httpClientFactory, logger, configuration),
            "zohobookings" => new ZohoBookingsService(credentialsService, httpClientFactory, logger, configuration),
            "prestashop" => new PrestaShopService(credentialsService, httpClientFactory, logger, configuration),
            "bigcommerce" => new BigCommerceService(credentialsService, httpClientFactory, logger, configuration),
            "polar" => new PolarService(credentialsService, httpClientFactory, logger, configuration),
            "paddle" => new PaddleService(credentialsService, httpClientFactory, logger, configuration),
            "gumroad" => new GumroadService(credentialsService, httpClientFactory, logger, configuration),
            "bluesky" => new BlueskyService(credentialsService, httpClientFactory, logger, configuration),
            "mastodon" => new MastodonService(credentialsService, httpClientFactory, logger, configuration),
            "linkedin" => new LinkedInService(credentialsService, httpClientFactory, logger, configuration),
            "youtube" => new YouTubeService(credentialsService, httpClientFactory, logger, configuration),
            "ghost" => new GhostService(credentialsService, httpClientFactory, logger, configuration),
            "facebook_pages" => new FacebookPagesService(credentialsService, httpClientFactory, logger, configuration),
            "instagram" => new InstagramService(credentialsService, httpClientFactory, logger, configuration),
            "threads" => new ThreadsService(credentialsService, httpClientFactory, logger, configuration),
            "supabase" => new SupabaseService(credentialsService, httpClientFactory, logger, configuration),
            "baserow" => new BaserowService(credentialsService, httpClientFactory, logger, configuration),
            "nocodb" => new NocoDbService(credentialsService, httpClientFactory, logger, configuration),
            "coda" => new CodaService(credentialsService, httpClientFactory, logger, configuration),
            "smartsuite" => new SmartSuiteService(credentialsService, httpClientFactory, logger, configuration),
            "yousign" => new YousignService(credentialsService, httpClientFactory, logger, configuration),
            "docusign" => new DocuSignService(credentialsService, httpClientFactory, logger, configuration),
            "pandadoc" => new PandaDocService(credentialsService, httpClientFactory, logger, configuration),
            "sellsy" => new SellsyService(credentialsService, httpClientFactory, logger, configuration),
            "axonaut" => new AxonautService(credentialsService, httpClientFactory, logger, configuration),
            "helpscout" => new HelpScoutService(credentialsService, httpClientFactory, logger, configuration),
            "crisp" => new CrispService(credentialsService, httpClientFactory, logger, configuration),
            "gorgias" => new GorgiasService(credentialsService, httpClientFactory, logger, configuration),
            "front" => new FrontService(credentialsService, httpClientFactory, logger, configuration),
            "livechat" => new LiveChatService(credentialsService, httpClientFactory, logger, configuration),
            "gitlab" => new GitLabService(credentialsService, httpClientFactory, logger, configuration),
            "sentry" => new SentryService(credentialsService, httpClientFactory, logger, configuration),
            "vercel" => new VercelService(credentialsService, httpClientFactory, logger, configuration),
            "pagerduty" => new PagerDutyService(credentialsService, httpClientFactory, logger, configuration),
            "bitbucket" => new BitbucketService(credentialsService, httpClientFactory, logger, configuration),
            "lucca" => new LuccaService(credentialsService, httpClientFactory, logger, configuration),
            "bamboohr" => new BambooHrService(credentialsService, httpClientFactory, logger, configuration),
            "personio" => new PersonioService(credentialsService, httpClientFactory, logger, configuration),
            "greenhouse" => new GreenhouseService(credentialsService, httpClientFactory, logger, configuration),
            "workable" => new WorkableService(credentialsService, httpClientFactory, logger, configuration),
            "zoho_crm" => new ZohoCrmService(credentialsService, httpClientFactory, logger, configuration),
            "close" => new CloseService(credentialsService, httpClientFactory, logger, configuration),
            "copper" => new CopperService(credentialsService, httpClientFactory, logger, configuration),
            "folk" => new FolkService(credentialsService, httpClientFactory, logger, configuration),
            "lemlist" => new LemlistService(credentialsService, httpClientFactory, logger, configuration),
            "zoom" => new ZoomService(credentialsService, httpClientFactory, logger, configuration),
            "dropbox" => new DropboxService(credentialsService, httpClientFactory, logger, configuration),
            "box" => new BoxService(credentialsService, httpClientFactory, logger, configuration),
            "miro" => new MiroService(credentialsService, httpClientFactory, logger, configuration),
            "mollie" => new MollieService(credentialsService, httpClientFactory, logger, configuration),
            "paypal" => new PayPalService(credentialsService, httpClientFactory, logger, configuration),
            "pennylane" => new PennylaneService(credentialsService, httpClientFactory, logger, configuration),
            "qonto" => new QontoService(credentialsService, httpClientFactory, logger, configuration),
            "twilio" => new TwilioService(credentialsService, httpClientFactory, logger, configuration),
            "whatsapp" => new WhatsAppService(credentialsService, httpClientFactory, logger, configuration),
            "sendgrid" => new SendGridService(credentialsService, httpClientFactory, logger, configuration),
            "postmark" => new PostmarkService(credentialsService, httpClientFactory, logger, configuration),
            "mailgun" => new MailgunService(credentialsService, httpClientFactory, logger, configuration),
            "woocommerce" => new WooCommerceService(credentialsService, httpClientFactory, logger, configuration),
            "klaviyo" => new KlaviyoService(credentialsService, httpClientFactory, logger, configuration),
            "activecampaign" => new ActiveCampaignService(credentialsService, httpClientFactory, logger, configuration),
            "webflow" => new WebflowService(credentialsService, httpClientFactory, logger, configuration),
            "contentful" => new ContentfulService(credentialsService, httpClientFactory, logger, configuration),
            "zendesk" => new ZendeskService(credentialsService, httpClientFactory, logger, configuration),
            "freshdesk" => new FreshdeskService(credentialsService, httpClientFactory, logger, configuration),
            "intercom" => new IntercomService(credentialsService, httpClientFactory, logger, configuration),
            "monday" => new MondayService(credentialsService, httpClientFactory, logger, configuration),
            "shopify" => new ShopifyService(credentialsService, httpClientFactory, logger, configuration),
            string other => throw new InvalidOperationException($"No service for connector '{other}'."),
        };
    }
}
