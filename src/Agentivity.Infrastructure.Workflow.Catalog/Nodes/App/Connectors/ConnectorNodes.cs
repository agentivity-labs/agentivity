using Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;
using Agentivity.Infrastructure.Workflow.Catalog.Services.Communication;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Agentivity.Infrastructure.Workflows.Interactions;
using Agentivity.Infrastructure.Workflows.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Nodes.App.Connectors;

public sealed class SlackConnectorNode : ConnectorNode
{
    public const string Type = "app.slack";

    public SlackConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, InteractionStore store, ILogger<SlackConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new SlackService(credentialsService, httpClientFactory, logger, configuration), store)
    {
        DefineMetadata(
            "Slack",
            "Sends, changes and reads Slack messages, shares files and reads channels and people, with no model and no tokens spent.",
            "app.messaging",
            whenToUse: "To post to Slack, read a channel or wait for someone's reply in a thread from a workflow. For an agent asking people in Slack, use a Slack Channel on the agent.",
            example: "operation: message.send, channel: C0123456789, text: The report is ready"
        );
        DefineIcon(NodeIcon.Material(0xe153, "#4a154b"));
    }
}

public sealed class HubSpotConnectorNode : ConnectorNode
{
    public const string Type = "app.hubspot";

    public HubSpotConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<HubSpotConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new HubSpotService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "HubSpot",
            "Creates, reads, finds and changes HubSpot contacts, companies, deals and tickets, and adds notes and tasks, with no model and no tokens spent.",
            "app.crm",
            whenToUse: "To keep HubSpot up to date from a workflow, or to read customers and deals from it. Properties HubSpot adds or a team creates go in 'properties', by internal name.",
            example: "operation: contact.upsert, email: anna@acme.co, first_name: Anna, properties: {\"lifecyclestage\": \"lead\"}"
        );
        DefineIcon(NodeIcon.Material(0xf051d, "#ff7a59"));
    }
}

public sealed class NotionConnectorNode : ConnectorNode
{
    public const string Type = "app.notion";

    public NotionConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<NotionConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new NotionService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Notion",
            "Creates, finds and changes Notion pages and database pages, and adds or reads their content, with no model and no tokens spent.",
            "app.notes",
            whenToUse: "To write results into Notion or read a database from a workflow. Each page or database must be shared with the connection in Notion. Give database fields as plain values in 'values'.",
            example: "operation: database_page.create, database: <data source ID>, values: {\"Name\": \"Launch\", \"Status\": \"Done\"}"
        );
        DefineIcon(NodeIcon.Material(0xe605, "#37352f"));
    }
}

public sealed class HubSpotConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<HubSpotConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.hubspot", new HubSpotService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xf051d, "#ff7a59"));

public sealed class NotionConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<NotionConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.notion", new NotionService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe605, "#37352f"));

public sealed class GoogleSheetsConnectorNode : ConnectorNode
{
    public const string Type = "app.google_sheets";

    public GoogleSheetsConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<GoogleSheetsConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new GoogleSheetsService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Google Sheets",
            "Reads the rows of a Google Sheets sheet as records, adds rows, and updates or clears cells. Uses no AI model and no tokens.",
            "app.spreadsheets",
            whenToUse: "To read a table kept in Google Sheets from a workflow, or to write results into one. Give the spreadsheet by its address; the connection's Google account must be able to open it.",
            example: "operation: rows.append, spreadsheet: https://docs.google.com/spreadsheets/d/…, range: Leads, rows: [{\"Name\": \"Anna\", \"Email\": \"anna@acme.co\"}]"
        );
        DefineIcon(NodeIcon.Material(0xe63a, "#0f9d58"));
    }
}

public sealed class GoogleCalendarConnectorNode : ConnectorNode
{
    public const string Type = "app.google_calendar";

    public GoogleCalendarConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<GoogleCalendarConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new GoogleCalendarService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Google Calendar",
            "Lists, reads, creates, updates and deletes Google Calendar events. Uses no AI model and no tokens.",
            "app.calendar",
            whenToUse: "To put meetings or deadlines in a Google calendar from a workflow, or to read what is planned. Without a calendar ID, it uses the account's own calendar.",
            example: "operation: event.create, title: Kick-off with Acme, start: 2026-11-12T10:00, end: 2026-11-12T11:00, time_zone: Europe/Brussels"
        );
        DefineIcon(NodeIcon.Material(0xe23e, "#4285f4"));
    }
}

public sealed class GoogleSheetsConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<GoogleSheetsConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.google_sheets", new GoogleSheetsService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe63a, "#0f9d58"));

public sealed class GoogleCalendarConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<GoogleCalendarConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.google_calendar", new GoogleCalendarService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe23e, "#4285f4"));

public sealed class TelegramConnectorNode : ConnectorNode
{
    public const string Type = "app.telegram";

    public TelegramConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<TelegramConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new TelegramService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Telegram",
            "Sends, edits and deletes Telegram messages, photos and files with a bot, and reads a chat's details. Uses no AI model and no tokens.",
            "app.messaging",
            whenToUse: "To send a result, an alert or a report to a Telegram chat, group or channel from a workflow. A person must start the bot first; a group or a channel must add it.",
            example: "operation: message.send, chat_id: -1001234567890, text: The weekly report is ready"
        );
        DefineIcon(NodeIcon.Material(0xe571, "#26a5e4"));
    }
}

public sealed class TelegramConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<TelegramConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.telegram", new TelegramService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe571, "#26a5e4"));

public sealed class DiscordConnectorNode : ConnectorNode
{
    public const string Type = "app.discord";

    public DiscordConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<DiscordConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new DiscordService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Discord",
            "Posts, edits, reads and deletes Discord messages in a server's channels with a bot, and adds reactions. Uses no AI model and no tokens.",
            "app.messaging",
            whenToUse: "To post to a Discord community from a workflow, or to read what was said in a channel. The bot must be invited to the server; to read messages, it also needs the Message Content intent.",
            example: "operation: message.send, channel: 1234567890123456789, content: Version 2.4 is out"
        );
        DefineIcon(NodeIcon.Material(0xe2c3, "#5865f2"));
    }
}

public sealed class DiscordConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<DiscordConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.discord", new DiscordService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe2c3, "#5865f2"));

public sealed class AirtableConnectorNode : ConnectorNode
{
    public const string Type = "app.airtable";

    public AirtableConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<AirtableConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new AirtableService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Airtable",
            "Lists, reads, adds, updates and deletes the records of an Airtable table. Uses no AI model and no tokens.",
            "app.spreadsheets",
            whenToUse: "To keep an Airtable table up to date from a workflow, or to read its records. Give the fields by their name in 'fields'; the base must be in the token's access.",
            example: "operation: record.upsert, base: appXXXXXXXXXXXXXX, table: Leads, merge_on: Email, fields: {\"Email\": \"anna@acme.co\", \"Status\": \"Lead\"}"
        );
        DefineIcon(NodeIcon.Material(0xe2e9, "#fcb400"));
    }
}

public sealed class AirtableConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<AirtableConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.airtable", new AirtableService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe2e9, "#fcb400"));

public sealed class StripeConnectorNode : ConnectorNode
{
    public const string Type = "app.stripe";

    public StripeConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<StripeConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new StripeService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Stripe",
            "Creates, finds and changes Stripe customers, reads payments, invoices and the balance, and makes payment links. Uses no AI model and no tokens.",
            "app.payments",
            whenToUse: "To follow customers and payments in Stripe from a workflow, or to send a customer a link to pay. Use a test key (sk_test_ or rk_test_) to try a workflow without real money.",
            example: "operation: payment_link.create, price: price_1QxYz…, quantity: 1"
        );
        DefineIcon(NodeIcon.Material(0xe19f, "#635bff"));
    }
}

public sealed class StripeConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<StripeConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.stripe", new StripeService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe19f, "#635bff"));

public sealed class BrevoConnectorNode : ConnectorNode
{
    public const string Type = "app.brevo";

    public BrevoConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<BrevoConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new BrevoService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Brevo",
            "Sends emails through Brevo, written here or from a template, and creates, reads, updates and deletes contacts and their lists. Uses no AI model and no tokens.",
            "app.email_marketing",
            whenToUse: "To send an email to a customer, or to keep Brevo's contacts and lists up to date, from a workflow. The sender's address must be verified in Brevo.",
            example: "operation: contact.upsert, email: anna@acme.co, attributes: {\"FIRSTNAME\": \"Anna\"}, list_ids: 7"
        );
        DefineIcon(NodeIcon.Material(0xe3c3, "#0b996e"));
    }
}

public sealed class BrevoConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<BrevoConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.brevo", new BrevoService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe3c3, "#0b996e"));

public sealed class GoogleDocsConnectorNode : ConnectorNode
{
    public const string Type = "app.google_docs";

    public GoogleDocsConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<GoogleDocsConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new GoogleDocsService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Google Docs",
            "Creates Google Docs documents, reads their text, adds text at their end and replaces words in them, to fill a template for instance. Uses no AI model and no tokens.",
            "app.documents",
            whenToUse: "To write a report or a letter into a Google document from a workflow, or to read one. Give the document by its address; the connection's Google account must be able to open it.",
            example: "operation: document.replace, document: https://docs.google.com/document/d/…, find: {{client}}, replace_with: Acme"
        );
        DefineIcon(NodeIcon.Material(0xe0a2, "#4285f4"));
    }
}

public sealed class GoogleDocsConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<GoogleDocsConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.google_docs", new GoogleDocsService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe0a2, "#4285f4"));

public sealed class GoogleDriveConnectorNode : ConnectorNode
{
    public const string Type = "app.google_drive";

    public GoogleDriveConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<GoogleDriveConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new GoogleDriveService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Google Drive",
            "Uploads files to Google Drive, creates folders, and lists, reads as text, shares or moves to the bin the files it made. Uses no AI model and no tokens.",
            "app.files",
            whenToUse: "To keep the files a workflow makes in Google Drive and share them. It sees only the files this connection made or that were opened with Agentivity, never the rest of the Drive.",
            example: "operation: file.upload, name: report.html, text: <h1>Report</h1>…, convert: true"
        );
        DefineIcon(NodeIcon.Material(0xe2a3, "#1a73e8"));
    }
}

public sealed class GoogleDriveConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<GoogleDriveConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.google_drive", new GoogleDriveService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe2a3, "#1a73e8"));

public sealed class GoogleSlidesConnectorNode : ConnectorNode
{
    public const string Type = "app.google_slides";

    public GoogleSlidesConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<GoogleSlidesConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new GoogleSlidesService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Google Slides",
            "Creates Google Slides presentations, adds slides with a title and text, reads their text and replaces words in them. Uses no AI model and no tokens.",
            "app.documents",
            whenToUse: "To build a presentation from a workflow, or to fill a template presentation with a customer's details. Give the presentation by its address; the connection's Google account must be able to open it.",
            example: "operation: slide.add, presentation: https://docs.google.com/presentation/d/…, slide_title: Results, body: Sales up 12%"
        );
        DefineIcon(NodeIcon.Material(0xe5c0, "#f4b400"));
    }
}

public sealed class GoogleSlidesConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<GoogleSlidesConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.google_slides", new GoogleSlidesService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe5c0, "#f4b400"));

public sealed class GoogleFormsConnectorNode : ConnectorNode
{
    public const string Type = "app.google_forms";

    public GoogleFormsConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<GoogleFormsConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new GoogleFormsService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Google Forms",
            "Creates Google Forms with their questions, reads them, and reads the answers people sent, by question. Uses no AI model and no tokens.",
            "app.forms",
            whenToUse: "To create a form from a workflow and send its address, or to read the answers people sent. Give the form by the address of its editor.",
            example: "operation: response.list, form: https://docs.google.com/forms/d/…/edit, since: 2026-11-12T08:00:00Z"
        );
        DefineIcon(NodeIcon.Material(0xe0a5, "#673ab7"));
    }
}

public sealed class GoogleFormsConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<GoogleFormsConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.google_forms", new GoogleFormsService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe0a5, "#673ab7"));

public sealed class GoogleContactsConnectorNode : ConnectorNode
{
    public const string Type = "app.google_contacts";

    public GoogleContactsConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<GoogleContactsConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new GoogleContactsService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Google Contacts",
            "Lists, finds, creates, updates and deletes the contacts of a Google account. Uses no AI model and no tokens.",
            "app.crm",
            whenToUse: "To save the people a workflow deals with in the account's Google Contacts, or to find someone's email address or phone number.",
            example: "operation: contact.create, first_name: Anna, last_name: Martin, email: anna@acme.co, company: Acme"
        );
        DefineIcon(NodeIcon.Material(0xe18f, "#1a73e8"));
    }
}

public sealed class GoogleContactsConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<GoogleContactsConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.google_contacts", new GoogleContactsService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe18f, "#1a73e8"));

public sealed class GoogleTasksConnectorNode : ConnectorNode
{
    public const string Type = "app.google_tasks";

    public GoogleTasksConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<GoogleTasksConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new GoogleTasksService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Google Tasks",
            "Lists, creates, updates, completes and deletes tasks in Google Tasks. Uses no AI model and no tokens.",
            "app.tasks",
            whenToUse: "To put to-dos in a Google task list from a workflow, or to read what is left to do. Without a list, it uses the account's default list.",
            example: "operation: task.create, title: Call Acme back, due: 2026-11-14"
        );
        DefineIcon(NodeIcon.Material(0xe646, "#1a73e8"));
    }
}

public sealed class GoogleTasksConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<GoogleTasksConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.google_tasks", new GoogleTasksService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe646, "#1a73e8"));

public sealed class ResendConnectorNode : ConnectorNode
{
    public const string Type = "app.resend";

    public ResendConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<ResendConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new ResendService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Resend",
            "Sends emails through Resend and reads them, and adds, reads, changes and deletes contacts. Uses no AI model and no tokens.",
            "app.email_marketing",
            whenToUse: "To send an email from a workflow, from an address of a domain checked in Resend, and to keep its contacts up to date.",
            example: "operation: email.send, from: Acme <hello@acme.co>, to: anna@acme.co, subject: Your report, html: <p>Hello Anna</p>"
        );
        DefineIcon(NodeIcon.Material(0xe462, "#000000"));
    }
}

public sealed class ResendConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<ResendConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.resend", new ResendService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe462, "#000000"));

public sealed class MailerLiteConnectorNode : ConnectorNode
{
    public const string Type = "app.mailerlite";

    public MailerLiteConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<MailerLiteConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new MailerLiteService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "MailerLite",
            "Creates or updates MailerLite subscribers, reads and lists them, puts them in groups or takes them out, and removes or forgets them; makes campaigns, sends or schedules them, and reads their numbers. Uses no AI model and no tokens.",
            "app.email_marketing",
            whenToUse: "To keep MailerLite's subscribers and groups up to date from a workflow, for example after a form or a purchase, or to send a campaign an agent wrote.",
            example: "operation: subscriber.upsert, email: anna@acme.co, fields: {\"name\": \"Anna\"}, groups: 1234567"
        );
        DefineIcon(NodeIcon.Material(0xe138, "#09c269"));
    }
}

public sealed class MailerLiteConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<MailerLiteConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.mailerlite", new MailerLiteService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe138, "#09c269"));

public sealed class MailchimpConnectorNode : ConnectorNode
{
    public const string Type = "app.mailchimp";

    public MailchimpConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<MailchimpConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new MailchimpService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Mailchimp",
            "Adds or updates the contacts of a Mailchimp audience, reads and lists them, tags them, archives or deletes them; makes campaigns, tests, sends or schedules them, and reads their numbers. Uses no AI model and no tokens.",
            "app.email_marketing",
            whenToUse: "To keep a Mailchimp audience up to date from a workflow (a new customer subscribed, a tag after a purchase), or to send a campaign an agent wrote.",
            example: "operation: member.upsert, audience: <audience>, email: anna@acme.co, merge_fields: {\"FNAME\": \"Anna\"}"
        );
        DefineIcon(NodeIcon.Material(0xe3cf, "#ffe01b"));
    }
}

public sealed class MailchimpConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<MailchimpConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.mailchimp", new MailchimpService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe3cf, "#ffe01b"));

public sealed class GitHubConnectorNode : ConnectorNode
{
    public const string Type = "app.github";

    public GitHubConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<GitHubConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new GitHubService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "GitHub",
            "Opens, changes, reads, lists, comments and searches GitHub issues, and lists pull requests. Uses no AI model and no tokens.",
            "app.projects",
            whenToUse: "To turn a request, a bug report or an agent's finding into a GitHub issue, or to read what is open in a repository.",
            example: "operation: issue.create, repository: acme/website, title: Broken link on the pricing page, labels: bug"
        );
        DefineIcon(NodeIcon.Material(0xe176, "#24292f"));
    }
}

public sealed class GitHubConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<GitHubConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.github", new GitHubService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe176, "#24292f"));

public sealed class LinearConnectorNode : ConnectorNode
{
    public const string Type = "app.linear";

    public LinearConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<LinearConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new LinearService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Linear",
            "Creates, changes, reads, lists and comments Linear issues, and moves them to another state. Uses no AI model and no tokens.",
            "app.projects",
            whenToUse: "To turn a request or a bug report into a Linear issue from a workflow, or to follow the issues of a team.",
            example: "operation: issue.update, issue: ENG-123, state: In Progress"
        );
        DefineIcon(NodeIcon.Material(0xf059c, "#5e6ad2"));
    }
}

public sealed class LinearConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<LinearConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.linear", new LinearService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xf059c, "#5e6ad2"));

public sealed class TrelloConnectorNode : ConnectorNode
{
    public const string Type = "app.trello";

    public TrelloConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<TrelloConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new TrelloService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Trello",
            "Adds, changes, moves, reads, lists, comments and deletes Trello cards. Uses no AI model and no tokens.",
            "app.projects",
            whenToUse: "To put work on a Trello board from a workflow, or to read what a list holds. The board and its list are chosen from lists.",
            example: "operation: card.create, list: <list>, name: Call Acme back, due: 2026-11-14T17:00:00Z"
        );
        DefineIcon(NodeIcon.Material(0xe1b1, "#0079bf"));
    }
}

public sealed class TrelloConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<TrelloConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.trello", new TrelloService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe1b1, "#0079bf"));

public sealed class JiraConnectorNode : ConnectorNode
{
    public const string Type = "app.jira";

    public JiraConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<JiraConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new JiraService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Jira",
            "Creates, reads, changes, searches (JQL), moves along its workflow and comments Jira issues, on the company's own Jira site. Uses no AI model and no tokens.",
            "app.projects",
            whenToUse: "To turn a request or a bug report into a Jira issue from a workflow, or to follow the issues a JQL query finds.",
            example: "operation: issue.search, jql: project = ENG AND status != Done ORDER BY updated DESC"
        );
        DefineIcon(NodeIcon.Material(0xe256, "#0052cc"));
    }
}

public sealed class JiraConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<JiraConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.jira", new JiraService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe256, "#0052cc"));

public sealed class PipedriveConnectorNode : ConnectorNode
{
    public const string Type = "app.pipedrive";

    public PipedriveConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<PipedriveConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new PipedriveService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Pipedrive",
            "Creates, changes, reads and finds Pipedrive people, organizations and deals, and adds activities and notes. Uses no AI model and no tokens.",
            "app.crm",
            whenToUse: "To keep Pipedrive up to date from a workflow: a new lead, a deal moved to another stage, a call to plan.",
            example: "operation: deal.create, title: Acme - 20 seats, value: 4800, currency: EUR"
        );
        DefineIcon(NodeIcon.Material(0xf06be, "#1a1a1a"));
    }
}

public sealed class PipedriveConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<PipedriveConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.pipedrive", new PipedriveService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xf06be, "#1a1a1a"));

public sealed class TypeformConnectorNode : ConnectorNode
{
    public const string Type = "app.typeform";

    public TypeformConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<TypeformConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new TypeformService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Typeform",
            "Lists Typeform forms and reads, lists and deletes their responses. Uses no AI model and no tokens.",
            "app.forms",
            whenToUse: "To read a form's responses from a workflow. To start something when a response comes in, use Typeform's trigger.",
            example: "operation: response.list, form_id: <form>, since: 2026-11-01T00:00:00Z"
        );
        DefineIcon(NodeIcon.Material(0xe4ff, "#262627"));
    }
}

public sealed class TypeformConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<TypeformConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.typeform", new TypeformService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe4ff, "#262627"));

public sealed class TallyConnectorNode : ConnectorNode
{
    public const string Type = "app.tally";

    public TallyConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<TallyConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new TallyService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Tally",
            "Lists Tally forms and their questions, and reads and deletes their submissions. Uses no AI model and no tokens.",
            "app.forms",
            whenToUse: "To read a Tally form's submissions from a workflow. To start something when a form is submitted, use Tally's trigger.",
            example: "operation: submission.list, form_id: <form>, filter: completed"
        );
        DefineIcon(NodeIcon.Material(0xe256, "#0f172a"));
    }
}

public sealed class TallyConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<TallyConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.tally", new TallyService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe256, "#0f172a"));

public sealed class CalendlyConnectorNode : ConnectorNode
{
    public const string Type = "app.calendly";

    public CalendlyConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<CalendlyConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new CalendlyService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Calendly",
            "Lists your Calendly event types and meetings, reads their invitees, cancels a meeting and makes one-time booking links. Uses no AI model and no tokens.",
            "app.calendar",
            whenToUse: "To send someone a link to book a meeting, or to read and cancel meetings, from a workflow. To start something when a meeting is booked or canceled, use Calendly's triggers.",
            example: "operation: scheduling_link.create, event_type: https://api.calendly.com/event_types/<id>"
        );
        DefineIcon(NodeIcon.Material(0xe23f, "#006bff"));
    }
}

public sealed class CalendlyConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<CalendlyConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.calendly", new CalendlyService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe23f, "#006bff"));

public sealed class CalComConnectorNode : ConnectorNode
{
    public const string Type = "app.calcom";

    public CalComConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<CalComConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new CalComService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Cal.com",
            "Lists Cal.com event types and free slots, and makes, reads, lists, moves and cancels bookings. Uses no AI model and no tokens.",
            "app.calendar",
            whenToUse: "To find a free time and book it for someone, or to move or cancel a booking, from a workflow. To start something when a booking is made, moved or canceled, use Cal.com's triggers.",
            example: "operation: booking.create, event_type_id: <type>, start: 2026-11-16T09:00:00Z, name: Anna, email: anna@acme.co"
        );
        DefineIcon(NodeIcon.Material(0xf06bb, "#111827"));
    }
}

public sealed class CalComConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<CalComConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.calcom", new CalComService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xf06bb, "#111827"));

public sealed class AsanaConnectorNode : ConnectorNode
{
    public const string Type = "app.asana";

    public AsanaConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<AsanaConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new AsanaService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Asana",
            "Lists Asana projects and people, and creates, changes, reads, lists, comments and deletes tasks. Uses no AI model and no tokens.",
            "app.projects",
            whenToUse: "To turn a request into an Asana task from a workflow, or to follow a project's tasks.",
            example: "operation: task.create, project: <project>, name: Call Acme back, due_on: 2026-11-20"
        );
        DefineIcon(NodeIcon.Material(0xe114, "#f06a6a"));
    }
}

public sealed class AsanaConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<AsanaConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.asana", new AsanaService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe114, "#f06a6a"));

public sealed class ClickUpConnectorNode : ConnectorNode
{
    public const string Type = "app.clickup";

    public ClickUpConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<ClickUpConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new ClickUpService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "ClickUp",
            "Creates, changes, reads, lists, comments and deletes ClickUp tasks. Uses no AI model and no tokens.",
            "app.projects",
            whenToUse: "To put work in a ClickUp list from a workflow, or to follow a list's tasks. To start something when a task is created or changes status, use ClickUp's triggers.",
            example: "operation: task.create, list_id: <list>, name: Call Acme back, priority: 2"
        );
        DefineIcon(NodeIcon.Material(0xe646, "#7b68ee"));
    }
}

public sealed class ClickUpConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<ClickUpConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.clickup", new ClickUpService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe646, "#7b68ee"));

public sealed class TodoistConnectorNode : ConnectorNode
{
    public const string Type = "app.todoist";

    public TodoistConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<TodoistConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new TodoistService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Todoist",
            "Lists Todoist projects, and adds, changes, finds, completes, reopens, deletes and comments tasks. Uses no AI model and no tokens.",
            "app.tasks",
            whenToUse: "To add a task to someone's Todoist from a workflow, or to read what is due today.",
            example: "operation: task.create, content: Call Acme back, due_string: tomorrow at 9"
        );
        DefineIcon(NodeIcon.Material(0xe15b, "#e44332"));
    }
}

public sealed class TodoistConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<TodoistConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.todoist", new TodoistService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe15b, "#e44332"));

public sealed class AttioConnectorNode : ConnectorNode
{
    public const string Type = "app.attio";

    public AttioConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<AttioConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new AttioService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Attio",
            "Finds, creates, updates and deletes Attio records of any object (people, companies, deals…), and adds notes and tasks. Uses no AI model and no tokens.",
            "app.crm",
            whenToUse: "To keep Attio up to date from a workflow: a new lead, a company to enrich, a note after a call. To start something when a record is created or changes, use Attio's triggers.",
            example: "operation: record.upsert, object: people, matching_attribute: email_addresses, values: {\"email_addresses\": [\"anna@acme.co\"]}"
        );
        DefineIcon(NodeIcon.Material(0xe18f, "#1a1a1a"));
    }
}

public sealed class AttioConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<AttioConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.attio", new AttioService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe18f, "#1a1a1a"));

public sealed class ZendeskConnectorNode : ConnectorNode
{
    public const string Type = "app.zendesk";

    public ZendeskConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<ZendeskConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new ZendeskService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Zendesk",
            "Lists, finds, opens, updates and comments Zendesk tickets, and finds and adds people. Uses no AI model and no tokens.",
            "app.support",
            whenToUse: "To handle support tickets in Zendesk from a workflow: open one from a form, reply or add a note, change its status. To start something when a ticket is opened, moves or gets a comment, use Zendesk's triggers.",
            example: "operation: ticket.comment, ticket_id: 14038, comment: Thanks, it is fixed., public: true, status: solved"
        );
        DefineIcon(NodeIcon.Material(0xe302, "#03363d"));
    }
}

public sealed class ZendeskConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<ZendeskConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.zendesk", new ZendeskService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe302, "#03363d"));

public sealed class FreshdeskConnectorNode : ConnectorNode
{
    public const string Type = "app.freshdesk";

    public FreshdeskConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<FreshdeskConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new FreshdeskService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Freshdesk",
            "Lists, finds, opens, updates, replies to and notes Freshdesk tickets, and reads and keeps contacts. Uses no AI model and no tokens.",
            "app.support",
            whenToUse: "To handle support tickets in Freshdesk from a workflow: open one, reply to the customer, add a private note, close it.",
            example: "operation: ticket.reply, ticket_id: 42, body: Thanks, it is fixed."
        );
        DefineIcon(NodeIcon.Material(0xe186, "#25c16f"));
    }
}

public sealed class FreshdeskConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<FreshdeskConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.freshdesk", new FreshdeskService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe186, "#25c16f"));

public sealed class IntercomConnectorNode : ConnectorNode
{
    public const string Type = "app.intercom";

    public IntercomConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<IntercomConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new IntercomService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Intercom",
            "Finds, reads, creates and updates Intercom contacts, and finds, replies to, notes, assigns and closes conversations. Uses no AI model and no tokens.",
            "app.support",
            whenToUse: "To keep Intercom up to date from a workflow, or to answer a conversation as a teammate: a lead to add, a reply, a note, a conversation to close.",
            example: "operation: conversation.reply, conversation_id: 123456, admin_id: 789, body: Thanks for waiting!"
        );
        DefineIcon(NodeIcon.Material(0xe2c3, "#286efa"));
    }
}

public sealed class IntercomConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<IntercomConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.intercom", new IntercomService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe2c3, "#286efa"));

public sealed class MondayConnectorNode : ConnectorNode
{
    public const string Type = "app.monday";

    public MondayConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<MondayConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new MondayService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "monday.com",
            "Lists monday.com boards, their columns and items, and adds, changes, moves, archives and deletes items and their updates. Uses no AI model and no tokens.",
            "app.projects",
            whenToUse: "To keep a monday.com board up to date from a workflow: an item for each new lead, a status to change, an update to post. To start something when an item is added, changes or gets an update, use monday.com's triggers.",
            example: "operation: item.create, board_id: 1234567890, item_name: Acme - onboarding, column_values: {\"status\": {\"label\": \"Working on it\"}}"
        );
        DefineIcon(NodeIcon.Material(0xf059c, "#ff3d57"));
    }
}

public sealed class MondayConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<MondayConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.monday", new MondayService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xf059c, "#ff3d57"));

public sealed class ShopifyConnectorNode : ConnectorNode
{
    public const string Type = "app.shopify";

    public ShopifyConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<ShopifyConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new ShopifyService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Shopify",
            "Lists and reads Shopify orders, products and customers, adds products and customers, changes products and tags orders and customers. Uses no AI model and no tokens.",
            "app.ecommerce",
            whenToUse: "To work with a Shopify store from a workflow: read an order, add a product as a draft, tag a customer. To start something when an order is placed, paid or fulfilled, or a customer is added, use Shopify's triggers.",
            example: "operation: order.add_tags, order_id: 5551234567890, tags: gift, priority"
        );
        DefineIcon(NodeIcon.Material(0xe59a, "#5e8e3e"));
    }
}

public sealed class ShopifyConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<ShopifyConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.shopify", new ShopifyService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe59a, "#5e8e3e"));

public sealed class WooCommerceConnectorNode : ConnectorNode
{
    public const string Type = "app.woocommerce";

    public WooCommerceConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<WooCommerceConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new WooCommerceService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "WooCommerce",
            "Lists and reads WooCommerce orders, changes their status and adds notes, and lists, adds and changes products and customers. Uses no AI model and no tokens.",
            "app.ecommerce",
            whenToUse: "To work with a WooCommerce store from a workflow: complete an order, note it, add a product as a draft, find a customer. To start something when an order is placed or changes, or a customer is added, use WooCommerce's triggers.",
            example: "operation: order.update_status, order_id: 1234, status: completed"
        );
        DefineIcon(NodeIcon.Material(0xe59a, "#7f54b3"));
    }
}

public sealed class WooCommerceConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<WooCommerceConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.woocommerce", new WooCommerceService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe59a, "#7f54b3"));

public sealed class KlaviyoConnectorNode : ConnectorNode
{
    public const string Type = "app.klaviyo";

    public KlaviyoConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<KlaviyoConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new KlaviyoService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Klaviyo",
            "Finds, reads and keeps Klaviyo profiles, subscribes them to lists, tracks what customers did for Klaviyo's flows, and lists lists and campaigns. Uses no AI model and no tokens.",
            "app.email_marketing",
            whenToUse: "To keep Klaviyo up to date from a workflow: a new customer as a profile, a subscription with consent, an event that starts a flow (Started Trial, Placed Order).",
            example: "operation: event.create, metric: Started Trial, email: anna@acme.co, properties: {\"plan\": \"pro\"}"
        );
        DefineIcon(NodeIcon.Material(0xe3c3, "#232426"));
    }
}

public sealed class KlaviyoConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<KlaviyoConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.klaviyo", new KlaviyoService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe3c3, "#232426"));

public sealed class ActiveCampaignConnectorNode : ConnectorNode
{
    public const string Type = "app.activecampaign";

    public ActiveCampaignConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<ActiveCampaignConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new ActiveCampaignService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "ActiveCampaign",
            "Finds, reads and keeps ActiveCampaign contacts, tags them, adds them to lists and notes them, and lists, adds and changes deals. Uses no AI model and no tokens.",
            "app.email_marketing",
            whenToUse: "To keep ActiveCampaign up to date from a workflow: a new lead as a contact, a tag that starts an automation, a deal. To start something when a contact subscribes, changes or is tagged, or a deal is added, use ActiveCampaign's triggers.",
            example: "operation: contact.add_tag, contact: anna@acme.co, tag: trial-started"
        );
        DefineIcon(NodeIcon.Material(0xe138, "#004cff"));
    }
}

public sealed class ActiveCampaignConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<ActiveCampaignConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.activecampaign", new ActiveCampaignService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe138, "#004cff"));

public sealed class WebflowConnectorNode : ConnectorNode
{
    public const string Type = "app.webflow";

    public WebflowConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<WebflowConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new WebflowService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Webflow",
            "Lists Webflow sites and CMS collections, lists, reads, adds, changes and publishes collection items, and lists form submissions. Uses no AI model and no tokens.",
            "app.cms",
            whenToUse: "To publish to a Webflow site's CMS from a workflow: an article as a draft, then live. To start something when a form is sent, a CMS item is added or an order is placed, use Webflow's triggers.",
            example: "operation: item.create, site_id: <site>, collection_id: <collection>, name: Our new offer, field_data: {\"post-body\": \"<p>Hello</p>\"}"
        );
        DefineIcon(NodeIcon.Material(0xe6dd, "#146ef5"));
    }
}

public sealed class WebflowConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<WebflowConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.webflow", new WebflowService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe6dd, "#146ef5"));

public sealed class ContentfulConnectorNode : ConnectorNode
{
    public const string Type = "app.contentful";

    public ContentfulConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<ContentfulConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new ContentfulService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Contentful",
            "Lists Contentful content types and assets, and lists, reads, adds, changes, publishes and unpublishes entries. Uses no AI model and no tokens.",
            "app.cms",
            whenToUse: "To write content into Contentful from a workflow: an entry as a draft, then published. To start something when an entry or an asset is published, use Contentful's triggers.",
            example: "operation: entry.create, space: <space>, content_type: blogPost, fields: {\"title\": \"Hello\"}, locale: en-US"
        );
        DefineIcon(NodeIcon.Material(0xe0a2, "#0033a3"));
    }
}

public sealed class ContentfulConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<ContentfulConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.contentful", new ContentfulService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe0a2, "#0033a3"));

public sealed class TwilioConnectorNode : ConnectorNode
{
    public const string Type = "app.twilio";

    public TwilioConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<TwilioConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new TwilioService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Twilio",
            "Sends text messages by SMS or WhatsApp from a Twilio number, reads what was sent and received, and lists the account's numbers. Uses no AI model and no tokens.",
            "app.messaging",
            whenToUse: "To text someone from a workflow: a reminder, a code, an alert, by SMS or WhatsApp. To start something when one of the account's numbers gets a message, use Twilio's trigger.",
            example: "operation: message.send, to: +33612345678, from: +33755501234, body: Your order has shipped."
        );
        DefineIcon(NodeIcon.Material(0xe5c9, "#f22f46"));
    }
}

public sealed class TwilioConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<TwilioConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.twilio", new TwilioService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe5c9, "#f22f46"));

public sealed class WhatsAppConnectorNode : ConnectorNode
{
    public const string Type = "app.whatsapp";

    public WhatsAppConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<WhatsAppConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new WhatsAppService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "WhatsApp Business",
            "Sends WhatsApp texts and approved templates from a business number, marks messages read, and lists the templates. Uses no AI model and no tokens.",
            "app.messaging",
            whenToUse: "To write to customers on WhatsApp from a workflow: a reply within 24 hours of their message, or an approved template otherwise. To start something when someone writes to the business number, use WhatsApp's trigger.",
            example: "operation: message.send_template, to: +33612345678, template: order_shipped, language: fr, parameters: [\"Anna\", \"#1001\"]"
        );
        DefineIcon(NodeIcon.Material(0xe153, "#25d366"));
    }
}

public sealed class WhatsAppConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<WhatsAppConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.whatsapp", new WhatsAppService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe153, "#25d366"));

public sealed class SendGridConnectorNode : ConnectorNode
{
    public const string Type = "app.sendgrid";

    public SendGridConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<SendGridConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new SendGridService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "SendGrid",
            "Sends email from a verified sender, written or from a dynamic template, and keeps marketing contacts and lists. Uses no AI model and no tokens.",
            "app.email",
            whenToUse: "To send a transactional email from a workflow with SendGrid. To start something when an email is delivered, opened, clicked or bounces, use SendGrid's triggers.",
            example: "operation: email.send, to: anna@acme.co, from: hello@acme.co, template_id: d-123, template_data: {\"first_name\": \"Anna\"}"
        );
        DefineIcon(NodeIcon.Material(0xe464, "#1a82e2"));
    }
}

public sealed class SendGridConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<SendGridConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.sendgrid", new SendGridService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe464, "#1a82e2"));

public sealed class PostmarkConnectorNode : ConnectorNode
{
    public const string Type = "app.postmark";

    public PostmarkConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<PostmarkConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new PostmarkService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Postmark",
            "Sends email, written or from a template, and lists what was sent, the bounces and the templates. Uses no AI model and no tokens.",
            "app.email",
            whenToUse: "To send a transactional email from a workflow with Postmark. To start something when an email arrives at the server's inbound address, or one sent is delivered, opened, clicked or bounces, use Postmark's triggers.",
            example: "operation: email.send_template, to: anna@acme.co, from: hello@acme.co, template_alias: welcome, template_model: {\"name\": \"Anna\"}"
        );
        DefineIcon(NodeIcon.Material(0xe2c8, "#ffde00"));
    }
}

public sealed class PostmarkConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<PostmarkConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.postmark", new PostmarkService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe2c8, "#ffde00"));

public sealed class MailgunConnectorNode : ConnectorNode
{
    public const string Type = "app.mailgun";

    public MailgunConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<MailgunConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new MailgunService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Mailgun",
            "Sends email from a Mailgun domain, written or from a template, lists the domains, and adds people to mailing lists. Uses no AI model and no tokens.",
            "app.email",
            whenToUse: "To send a transactional email from a workflow with Mailgun. To start something when an email arrives at an address of the domain, or one sent is delivered, opened, clicked or fails, use Mailgun's triggers.",
            example: "operation: email.send, to: anna@acme.co, from: Acme <hello@mg.acme.co>, subject: Welcome, text: Hello Anna"
        );
        DefineIcon(NodeIcon.Material(0xe3cf, "#f06b66"));
    }
}

public sealed class MailgunConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<MailgunConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.mailgun", new MailgunService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe3cf, "#f06b66"));

public sealed class MollieConnectorNode : ConnectorNode
{
    public const string Type = "app.mollie";

    public MollieConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<MollieConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new MollieService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Mollie",
            "Makes Mollie payments and payment links to send to customers, lists and reads payments, refunds them, and keeps customers. Uses no AI model and no tokens.",
            "app.payments",
            whenToUse: "To get paid through Mollie from a workflow: a payment or a link for an order, a refund a workflow decides. To start something when a payment or a link is paid, or a chargeback comes, use Mollie's triggers.",
            example: "operation: payment_link.create, amount: 49.90, currency: EUR, description: Order 1001"
        );
        DefineIcon(NodeIcon.Material(0xe482, "#0a0a0a"));
    }
}

public sealed class MollieConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<MollieConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.mollie", new MollieService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe482, "#0a0a0a"));

public sealed class PayPalConnectorNode : ConnectorNode
{
    public const string Type = "app.paypal";

    public PayPalConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<PayPalConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new PayPalService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "PayPal",
            "Makes PayPal orders (paid at their approval address) and captures them, makes and sends invoices, lists transactions, and refunds captures. Uses no AI model and no tokens.",
            "app.payments",
            whenToUse: "To get paid through PayPal from a workflow: an order to approve, an invoice to send, a refund a workflow decides. To start something when a payment is received, an order approved, an invoice paid or a dispute opened, use PayPal's triggers.",
            example: "operation: invoice.create, recipient_email: anna@acme.co, items: [{\"name\": \"Consulting\", \"quantity\": 2, \"price\": \"400.00\"}]"
        );
        DefineIcon(NodeIcon.Material(0xe19f, "#003087"));
    }
}

public sealed class PayPalConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<PayPalConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.paypal", new PayPalService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe19f, "#003087"));

public sealed class PennylaneConnectorNode : ConnectorNode
{
    public const string Type = "app.pennylane";

    public PennylaneConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<PennylaneConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new PennylaneService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Pennylane",
            "Drafts, finalizes and marks paid Pennylane customer invoices, keeps customers, and lists supplier invoices, products and bank transactions. Uses no AI model and no tokens.",
            "app.finance",
            whenToUse: "To keep the books in Pennylane from a workflow: an invoice drafted for each order, a customer added, what was paid. To start something when a supplier e-invoice arrives or an e-invoice changes status, use Pennylane's triggers.",
            example: "operation: customer_invoice.create, customer_id: 42, lines: [{\"label\": \"Consulting\", \"quantity\": 2, \"unit_price\": \"400.00\", \"vat_rate\": \"FR_200\"}]"
        );
        DefineIcon(NodeIcon.Material(0xe50d, "#00b67a"));
    }
}

public sealed class PennylaneConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<PennylaneConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.pennylane", new PennylaneService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe50d, "#00b67a"));

public sealed class QontoConnectorNode : ConnectorNode
{
    public const string Type = "app.qonto";

    public QontoConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<QontoConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new QontoService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Qonto",
            "Reads Qonto bank accounts, balances and transactions, attaches receipts to transactions, and lists labels and members. Never moves money. Uses no AI model and no tokens.",
            "app.finance",
            whenToUse: "To follow a Qonto account from a workflow: the balance, the transactions without a receipt, a receipt to attach. To start something when money comes in or goes out, use Qonto's trigger.",
            example: "operation: transaction.attach_receipt, transaction_id: <id>, file_url: https://…/invoice-1001.pdf"
        );
        DefineIcon(NodeIcon.Material(0xe040, "#1d1d1b"));
    }
}

public sealed class QontoConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<QontoConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.qonto", new QontoService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe040, "#1d1d1b"));

public sealed class ZoomConnectorNode : ConnectorNode
{
    public const string Type = "app.zoom";

    public ZoomConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<ZoomConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new ZoomService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Zoom",
            "Schedules, changes and cancels Zoom meetings, lists who took part, lists recordings, and reads a meeting's transcript as text. Uses no AI model and no tokens.",
            "app.meetings",
            whenToUse: "To book a Zoom meeting from a workflow, or to read what was said in one. To start something when a meeting ends, or its recording or transcript is ready (to summarize it), use Zoom's triggers.",
            example: "operation: meeting.create, user: anna@acme.co, topic: Onboarding Acme, start_time: 2026-11-20T14:00:00, timezone: Europe/Paris, duration: 45"
        );
        DefineIcon(NodeIcon.Material(0xe6a8, "#0b5cff"));
    }
}

public sealed class ZoomConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<ZoomConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.zoom", new ZoomService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe6a8, "#0b5cff"));

public sealed class DropboxConnectorNode : ConnectorNode
{
    public const string Type = "app.dropbox";

    public DropboxConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<DropboxConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new DropboxService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Dropbox",
            "Lists, searches, reads (text), uploads, moves and deletes Dropbox files and folders, and gives shared links. Uses no AI model and no tokens.",
            "app.files",
            whenToUse: "To keep files in Dropbox from a workflow: a report written there, a contract found and shared, a text file read.",
            example: "operation: file.upload, path: /Reports/2026-11.md, text: # November"
        );
        DefineIcon(NodeIcon.Material(0xe16f, "#0061fe"));
    }
}

public sealed class DropboxConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<DropboxConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.dropbox", new DropboxService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe16f, "#0061fe"));

public sealed class BoxConnectorNode : ConnectorNode
{
    public const string Type = "app.box";

    public BoxConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<BoxConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new BoxService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Box",
            "Lists, searches, reads (text) and uploads Box files, makes folders, shares files by a link, and comments them. Uses no AI model and no tokens.",
            "app.files",
            whenToUse: "To keep files in Box from a workflow: a document filed in a folder, shared, commented. To start something when a file is put in a folder or commented, use Box's triggers.",
            example: "operation: file.upload, folder_id: 123456789, name: report.md, text: # November"
        );
        DefineIcon(NodeIcon.Material(0xe2a5, "#0061d5"));
    }
}

public sealed class BoxConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<BoxConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.box", new BoxService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe2a5, "#0061d5"));

public sealed class MiroConnectorNode : ConnectorNode
{
    public const string Type = "app.miro";

    public MiroConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<MiroConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new MiroService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Miro",
            "Lists, makes and shares Miro boards, lists their items, and adds sticky notes, cards and frames. Uses no AI model and no tokens.",
            "app.documents",
            whenToUse: "To put ideas, tasks or a meeting's outcomes on a Miro board from a workflow.",
            example: "operation: item.sticky_note, board_id: uXjVK…, content: Call Acme back, color: yellow"
        );
        DefineIcon(NodeIcon.Material(0xe1b2, "#ffd02f"));
    }
}

public sealed class MiroConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<MiroConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.miro", new MiroService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe1b2, "#ffd02f"));

public sealed class ZohoCrmConnectorNode : ConnectorNode
{
    public const string Type = "app.zoho_crm";

    public ZohoCrmConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<ZohoCrmConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new ZohoCrmService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Zoho CRM",
            "Lists, searches, reads, creates or updates and notes Zoho CRM records (leads, contacts, accounts, deals), and converts leads. Uses no AI model and no tokens.",
            "app.crm",
            whenToUse: "To keep Zoho CRM up to date from a workflow: a lead from a form, a note after a call, a deal moved. To start something when a lead, a contact or a deal is added, or a deal changes, use Zoho CRM's triggers.",
            example: "operation: record.upsert, module: Leads, data: {\"Last_Name\": \"Martin\", \"Email\": \"anna@acme.co\", \"Company\": \"Acme\"}"
        );
        DefineIcon(NodeIcon.Material(0xe2ee, "#e42527"));
    }
}

public sealed class ZohoCrmConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<ZohoCrmConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.zoho_crm", new ZohoCrmService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe2ee, "#e42527"));

public sealed class CloseConnectorNode : ConnectorNode
{
    public const string Type = "app.close";

    public CloseConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<CloseConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new CloseService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Close",
            "Lists, reads, adds and changes Close leads, and adds opportunities, notes and tasks to them. Uses no AI model and no tokens.",
            "app.crm",
            whenToUse: "To keep Close up to date from a workflow: a lead with its contact, an opportunity, a note or a task after a call. To start something when a lead is added or moves, or an opportunity is added or won, use Close's triggers.",
            example: "operation: opportunity.create, lead_id: lead_abc, value: 4800.00, confidence: 60"
        );
        DefineIcon(NodeIcon.Material(0xf06be, "#1463ff"));
    }
}

public sealed class CloseConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<CloseConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.close", new CloseService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xf06be, "#1463ff"));

public sealed class CopperConnectorNode : ConnectorNode
{
    public const string Type = "app.copper";

    public CopperConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<CopperConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new CopperService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Copper",
            "Searches, reads, adds and changes Copper people, companies, leads and opportunities, and adds notes and tasks. Uses no AI model and no tokens.",
            "app.crm",
            whenToUse: "To keep Copper up to date from a workflow. To start something when a lead, a person or an opportunity is added, or an opportunity changes, use Copper's triggers.",
            example: "operation: record.create, kind: leads, name: Anna Martin, email: anna@acme.co"
        );
        DefineIcon(NodeIcon.Material(0xe486, "#ff3465"));
    }
}

public sealed class CopperConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<CopperConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.copper", new CopperService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe486, "#ff3465"));

public sealed class FolkConnectorNode : ConnectorNode
{
    public const string Type = "app.folk";

    public FolkConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<FolkConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new FolkService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "folk",
            "Lists, reads, adds and changes folk people and companies, sorts them in groups, and adds notes. Uses no AI model and no tokens.",
            "app.crm",
            whenToUse: "To keep folk up to date from a workflow: a new contact in the right group, a note. To start something when a person or a company is added, or a person's groups change, use folk's triggers.",
            example: "operation: person.create, first_name: Anna, last_name: Martin, email: anna@acme.co, group_id: <group>"
        );
        DefineIcon(NodeIcon.Material(0xe18b, "#1a1a1a"));
    }
}

public sealed class FolkConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<FolkConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.folk", new FolkService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe18b, "#1a1a1a"));

public sealed class LemlistConnectorNode : ConnectorNode
{
    public const string Type = "app.lemlist";

    public LemlistConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<LemlistConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new LemlistService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "lemlist",
            "Lists lemlist campaigns, adds people to them, finds, pauses, resumes and removes leads, and lists what happened in the campaigns. Uses no AI model and no tokens.",
            "app.email_marketing",
            whenToUse: "To feed a lemlist campaign from a workflow: each new prospect added with a first line written for them. To start something when a lead replies, is interested, or an email bounces, use lemlist's triggers.",
            example: "operation: lead.add, campaign_id: <campaign>, email: anna@acme.co, first_name: Anna, icebreaker: Loved your talk at…"
        );
        DefineIcon(NodeIcon.Material(0xe36f, "#316bff"));
    }
}

public sealed class LemlistConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<LemlistConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.lemlist", new LemlistService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe36f, "#316bff"));

public sealed class LuccaConnectorNode : ConnectorNode
{
    public const string Type = "app.lucca";

    public LuccaConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<LuccaConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new LuccaService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Lucca",
            "Reads Lucca's people, departments and legal entities, and lists absences and leave requests. Reads only. Uses no AI model and no tokens.",
            "app.hr",
            whenToUse: "To know from a workflow who is who and who is away in Lucca: the team's absences next week, the leave requests waiting.",
            example: "operation: leave.list, from: 2026-11-23, to: 2026-11-27, department_id: 12"
        );
        DefineIcon(NodeIcon.Material(0xe0d6, "#4c63f0"));
    }
}

public sealed class LuccaConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<LuccaConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.lucca", new LuccaService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe0d6, "#4c63f0"));

public sealed class BambooHrConnectorNode : ConnectorNode
{
    public const string Type = "app.bamboohr";

    public BambooHrConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<BambooHrConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new BambooHrService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "BambooHR",
            "Lists, reads, adds and changes BambooHR employees, lists time off and who is out, requests time off, and lists open jobs and applications. Uses no AI model and no tokens.",
            "app.hr",
            whenToUse: "To keep BambooHR in step from a workflow: a new hire added, a time off request made, who is out this week. To start something when an employee is added or changes, use BambooHR's triggers.",
            example: "operation: time_off.whos_out, start: 2026-11-23, end: 2026-11-27"
        );
        DefineIcon(NodeIcon.Material(0xe0c8, "#73c41d"));
    }
}

public sealed class BambooHrConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<BambooHrConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.bamboohr", new BambooHrService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe0c8, "#73c41d"));

public sealed class PersonioConnectorNode : ConnectorNode
{
    public const string Type = "app.personio";

    public PersonioConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<PersonioConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new PersonioService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Personio",
            "Lists and reads Personio people, lists and requests absences, and lists the recruiting's applications. Uses no AI model and no tokens.",
            "app.hr",
            whenToUse: "To work with Personio from a workflow: who is absent, an absence entered, a candidate's applications. To start something when a person is added, or an absence is requested, approved or refused, use Personio's triggers.",
            example: "operation: absence.list, from: 2026-11-23, to: 2026-11-27"
        );
        DefineIcon(NodeIcon.Material(0xe23f, "#1e1e1e"));
    }
}

public sealed class PersonioConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<PersonioConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.personio", new PersonioService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe23f, "#1e1e1e"));

public sealed class GreenhouseConnectorNode : ConnectorNode
{
    public const string Type = "app.greenhouse";

    public GreenhouseConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<GreenhouseConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new GreenhouseService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Greenhouse",
            "Lists, reads and adds Greenhouse candidates with their application, adds notes, lists and moves applications, and lists jobs and users. Uses no AI model and no tokens.",
            "app.hr",
            whenToUse: "To feed Greenhouse from a workflow: a candidate from another source added to a job, a note after a call, an application moved to the next stage.",
            example: "operation: candidate.create, first_name: Anna, last_name: Martin, email: anna@acme.co, job_id: 4012345"
        );
        DefineIcon(NodeIcon.Material(0xe49c, "#24a47f"));
    }
}

public sealed class GreenhouseConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<GreenhouseConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.greenhouse", new GreenhouseService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe49c, "#24a47f"));

public sealed class WorkableConnectorNode : ConnectorNode
{
    public const string Type = "app.workable";

    public WorkableConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<WorkableConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new WorkableService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Workable",
            "Lists jobs and candidates, reads, adds, moves and comments Workable candidates, and lists members. Uses no AI model and no tokens.",
            "app.hr",
            whenToUse: "To feed Workable from a workflow, and to follow its pipeline. To start something when a candidate applies or moves to another stage, use Workable's triggers.",
            example: "operation: candidate.move, candidate_id: ce4da98, member_id: 13e0eb0e, target_stage: interview"
        );
        DefineIcon(NodeIcon.Material(0xe6f2, "#00756a"));
    }
}

public sealed class WorkableConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<WorkableConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.workable", new WorkableService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe6f2, "#00756a"));

public sealed class GitLabConnectorNode : ConnectorNode
{
    public const string Type = "app.gitlab";

    public GitLabConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<GitLabConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new GitLabService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "GitLab",
            "Lists GitLab projects, lists, reads, opens, changes, closes and comments issues, lists, reads and comments merge requests, and lists and runs pipelines. Uses no AI model and no tokens.",
            "app.dev",
            whenToUse: "To work with GitLab from a workflow: an issue opened from a support ticket, a merge request commented, a pipeline run. To start something when an issue or a merge request is opened, a merge request merged, or a pipeline fails, use GitLab's triggers.",
            example: "operation: issue.create, project: acme/website, title: Login fails on Safari, labels: bug"
        );
        DefineIcon(NodeIcon.Material(0xe176, "#fc6d26"));
    }
}

public sealed class GitLabConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<GitLabConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.gitlab", new GitLabService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe176, "#fc6d26"));

public sealed class SentryConnectorNode : ConnectorNode
{
    public const string Type = "app.sentry";

    public SentryConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<SentryConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new SentryService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Sentry",
            "Lists Sentry projects, lists and reads issues and their latest event with its stack trace, and resolves, ignores or assigns issues. Uses no AI model and no tokens.",
            "app.dev",
            whenToUse: "To follow errors from a workflow: the unresolved issues of the day, an issue's stack trace for an agent to look into, an issue resolved. To start something when an alert rule fires, use Sentry's trigger.",
            example: "operation: issue.list, query: is:unresolved level:error, period: 24h"
        );
        DefineIcon(NodeIcon.Material(0xe115, "#362d59"));
    }
}

public sealed class SentryConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<SentryConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.sentry", new SentryService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe115, "#362d59"));

public sealed class VercelConnectorNode : ConnectorNode
{
    public const string Type = "app.vercel";

    public VercelConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<VercelConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new VercelService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Vercel",
            "Lists Vercel projects and deployments, reads, redeploys, promotes to production and cancels deployments, and lists a project's environment variables by name. Uses no AI model and no tokens.",
            "app.dev",
            whenToUse: "To deploy with Vercel from a workflow: a redeploy, a promotion to production after a check. To start something when a deployment is ready, fails or is promoted, use Vercel's triggers.",
            example: "operation: deployment.promote, project_id: prj_123, deployment_id: dpl_456"
        );
        DefineIcon(NodeIcon.Material(0xf055d, "#000000"));
    }
}

public sealed class VercelConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<VercelConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.vercel", new VercelService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xf055d, "#000000"));

public sealed class PagerDutyConnectorNode : ConnectorNode
{
    public const string Type = "app.pagerduty";

    public PagerDutyConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<PagerDutyConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new PagerDutyService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "PagerDuty",
            "Lists, reads, opens, acknowledges, resolves and notes PagerDuty incidents, sends alerts to a service, and lists who is on call, services and users. Uses no AI model and no tokens.",
            "app.dev",
            whenToUse: "To handle incidents from a workflow: an alert sent when a check fails, a note with what an agent found, who is on call now. To start something when an incident is triggered, acknowledged or resolved, use PagerDuty's triggers.",
            example: "operation: alert.send, routing_key: <key>, summary: Checkout errors above 5%, source: shop-api, severity: critical"
        );
        DefineIcon(NodeIcon.Material(0xe450, "#06ac38"));
    }
}

public sealed class PagerDutyConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<PagerDutyConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.pagerduty", new PagerDutyService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe450, "#06ac38"));

public sealed class BitbucketConnectorNode : ConnectorNode
{
    public const string Type = "app.bitbucket";

    public BitbucketConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<BitbucketConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new BitbucketService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Bitbucket",
            "Lists Bitbucket repositories, lists, reads, opens and comments pull requests, and lists and runs pipelines. Uses no AI model and no tokens.",
            "app.dev",
            whenToUse: "To work with Bitbucket from a workflow: a pull request commented, a pipeline run. To start something when a pull request is opened or merged, or commits are pushed, use Bitbucket's triggers.",
            example: "operation: pull_request.comment, workspace: acme, repository: website, pull_request_id: 42, comment: Looks good."
        );
        DefineIcon(NodeIcon.Material(0xe3df, "#0052cc"));
    }
}

public sealed class BitbucketConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<BitbucketConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.bitbucket", new BitbucketService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe3df, "#0052cc"));

public sealed class HelpScoutConnectorNode : ConnectorNode
{
    public const string Type = "app.helpscout";

    public HelpScoutConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<HelpScoutConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new HelpScoutService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Help Scout",
            "Lists, reads, opens, replies to, notes and closes Help Scout conversations, and lists customers and mailboxes. Uses no AI model and no tokens.",
            "app.support",
            whenToUse: "To handle a Help Scout mailbox from a workflow: a reply, a private note, a conversation closed. To start something when a conversation arrives, a customer replies or a status changes, use Help Scout's triggers.",
            example: "operation: conversation.reply, conversation_id: 123456, text: Thanks, it is fixed., close: true"
        );
        DefineIcon(NodeIcon.Material(0xe621, "#1292ee"));
    }
}

public sealed class HelpScoutConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<HelpScoutConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.helpscout", new HelpScoutService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe621, "#1292ee"));

public sealed class CrispConnectorNode : ConnectorNode
{
    public const string Type = "app.crisp";

    public CrispConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<CrispConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new CrispService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Crisp",
            "Lists and reads Crisp conversations and their messages, writes as an operator or as a note, resolves conversations, and reads and adds people. Uses no AI model and no tokens.",
            "app.support",
            whenToUse: "To answer Crisp chats from a workflow, or to follow the ones not resolved.",
            example: "operation: conversation.send, session_id: session_x, content: Hello! How can I help?"
        );
        DefineIcon(NodeIcon.Material(0xe155, "#1972f5"));
    }
}

public sealed class CrispConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<CrispConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.crisp", new CrispService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe155, "#1972f5"));

public sealed class GorgiasConnectorNode : ConnectorNode
{
    public const string Type = "app.gorgias";

    public GorgiasConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<GorgiasConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new GorgiasService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Gorgias",
            "Lists, reads, opens, replies to (by email or as a note) and changes Gorgias tickets, and lists and adds customers. Uses no AI model and no tokens.",
            "app.support",
            whenToUse: "To handle an online store's support in Gorgias from a workflow: a reply, a note, a ticket closed. To start something when a ticket is opened or gets a message, use Gorgias's triggers.",
            example: "operation: ticket.reply, ticket_id: 1234, body: Your order has shipped."
        );
        DefineIcon(NodeIcon.Material(0xe33a, "#161616"));
    }
}

public sealed class GorgiasConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<GorgiasConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.gorgias", new GorgiasService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe33a, "#161616"));

public sealed class FrontConnectorNode : ConnectorNode
{
    public const string Type = "app.front";

    public FrontConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<FrontConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new FrontService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Front",
            "Lists, searches and reads Front conversations and their messages, archives, reopens and assigns them, comments and replies, and lists contacts and teammates. Uses no AI model and no tokens.",
            "app.support",
            whenToUse: "To work a Front inbox from a workflow: a reply drafted by an agent, a comment for the team, a conversation archived.",
            example: "operation: conversation.comment, conversation_id: cnv_123, body: The customer is on the Pro plan."
        );
        DefineIcon(NodeIcon.Material(0xe07d, "#a857f1"));
    }
}

public sealed class FrontConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<FrontConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.front", new FrontService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe07d, "#a857f1"));

public sealed class LiveChatConnectorNode : ConnectorNode
{
    public const string Type = "app.livechat";

    public LiveChatConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<LiveChatConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new LiveChatService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "LiveChat",
            "Lists LiveChat's chats going on, searches past chats, reads a chat, writes in it and ends it. Uses no AI model and no tokens.",
            "app.support",
            whenToUse: "To follow and answer LiveChat chats from a workflow. To start something when a chat starts or ends, use LiveChat's triggers.",
            example: "operation: chat.send, chat_id: QX12, text: One moment, I look into it."
        );
        DefineIcon(NodeIcon.Material(0xe4fa, "#ff5100"));
    }
}

public sealed class LiveChatConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<LiveChatConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.livechat", new LiveChatService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe4fa, "#ff5100"));

public sealed class YousignConnectorNode : ConnectorNode
{
    public const string Type = "app.yousign";

    public YousignConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<YousignConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new YousignService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Yousign",
            "Sends documents for signature with Yousign, lists and reads the signature requests, reminds the signers and cancels a request. Uses no AI model and no tokens.",
            "app.signature",
            whenToUse: "To have a contract, a quote or an offer signed from a workflow. To start something when a document is signed or declined, use Yousign's triggers.",
            example: "operation: signature_request.send, name: Service agreement, file_url: https://files.acme.co/contract.pdf, signers: Anna Lee <anna@acme.co>"
        );
        DefineIcon(NodeIcon.Material(0xf04f3, "#6c4cf1"));
    }
}

public sealed class YousignConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<YousignConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.yousign", new YousignService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xf04f3, "#6c4cf1"));

public sealed class DocuSignConnectorNode : ConnectorNode
{
    public const string Type = "app.docusign";

    public DocuSignConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<DocuSignConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new DocuSignService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "DocuSign",
            "Sends DocuSign envelopes from a template or a document, lists and reads them, resends and voids them, and lists the templates. Uses no AI model and no tokens.",
            "app.signature",
            whenToUse: "To have a document signed with DocuSign from a workflow. To start something when an envelope is completed, signed by a recipient or declined, use DocuSign's triggers.",
            example: "operation: envelope.send_template, template_id: 1a2b..., signers: Anna Lee <anna@acme.co> as Signer, subject: Please sign"
        );
        DefineIcon(NodeIcon.Material(0xe2d4, "#4c00ff"));
    }
}

public sealed class DocuSignConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<DocuSignConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.docusign", new DocuSignService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe2d4, "#4c00ff"));

public sealed class PandaDocConnectorNode : ConnectorNode
{
    public const string Type = "app.pandadoc";

    public PandaDocConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<PandaDocConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new PandaDocService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "PandaDoc",
            "Makes PandaDoc documents from templates and sends them, lists and reads the documents and templates. Uses no AI model and no tokens.",
            "app.signature",
            whenToUse: "To send a proposal, a quote or a contract made from a PandaDoc template from a workflow. To start something when a document is completed or declined, use PandaDoc's triggers.",
            example: "operation: document.create, template_id: abc..., recipients: Anna Lee <anna@acme.co> as Client, send: true"
        );
        DefineIcon(NodeIcon.Material(0xe1bf, "#248567"));
    }
}

public sealed class PandaDocConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<PandaDocConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.pandadoc", new PandaDocService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe1bf, "#248567"));

public sealed class SellsyConnectorNode : ConnectorNode
{
    public const string Type = "app.sellsy";

    public SellsyConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<SellsyConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new SellsyService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Sellsy",
            "Lists, reads and adds Sellsy companies and contacts, makes and reads quotes and invoices, changes a quote's status, and lists opportunities. Uses no AI model and no tokens.",
            "app.finance",
            whenToUse: "To make a quote for a customer from a workflow, or to follow quotes and invoices in Sellsy.",
            example: "operation: estimate.create, company_id: 123, lines: 2 x Consulting day @ 600"
        );
        DefineIcon(NodeIcon.Material(0xe52f, "#1f5ea8"));
    }
}

public sealed class SellsyConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<SellsyConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.sellsy", new SellsyService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe52f, "#1f5ea8"));

public sealed class AxonautConnectorNode : ConnectorNode
{
    public const string Type = "app.axonaut";

    public AxonautConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<AxonautConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new AxonautService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Axonaut",
            "Lists, reads and adds Axonaut companies and contacts, makes and reads quotes and invoices, writes a quote's answer, and lists payments. Uses no AI model and no tokens.",
            "app.finance",
            whenToUse: "To make a quote for a customer from a workflow, or to follow quotes, invoices and payments in Axonaut.",
            example: "operation: quotation.create, company_id: 123, lines: 2 x Consulting day @ 600 (20%)"
        );
        DefineIcon(NodeIcon.Material(0xe50d, "#ff6a3d"));
    }
}

public sealed class AxonautConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<AxonautConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.axonaut", new AxonautService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe50d, "#ff6a3d"));

public sealed class SupabaseConnectorNode : ConnectorNode
{
    public const string Type = "app.supabase";

    public SupabaseConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<SupabaseConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new SupabaseService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Supabase",
            "Lists, adds, upserts, changes and deletes the rows of a Supabase table with PostgREST's filters, lists the tables, and calls a database function. Uses no AI model and no tokens.",
            "app.spreadsheets",
            whenToUse: "To read or write an app's Supabase database from a workflow: a lead added, an order's status changed, a function called.",
            example: "operation: row.list, table: orders, filter: status=eq.pending, order: created_at.desc"
        );
        DefineIcon(NodeIcon.Material(0xe609, "#3ecf8e"));
    }
}

public sealed class SupabaseConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<SupabaseConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.supabase", new SupabaseService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe609, "#3ecf8e"));

public sealed class BaserowConnectorNode : ConnectorNode
{
    public const string Type = "app.baserow";

    public BaserowConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<BaserowConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new BaserowService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Baserow",
            "Lists, reads, adds (one or many), changes and deletes the rows of a Baserow table by field name, and lists its tables and fields. Uses no AI model and no tokens.",
            "app.spreadsheets",
            whenToUse: "To keep a Baserow table from a workflow: a row added, found or changed.",
            example: "operation: row.create, table_id: 123, fields: {\"Name\": \"Anna\", \"Status\": \"Lead\"}"
        );
        DefineIcon(NodeIcon.Material(0xe63c, "#5190ef"));
    }
}

public sealed class BaserowConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<BaserowConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.baserow", new BaserowService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe63c, "#5190ef"));

public sealed class NocoDbConnectorNode : ConnectorNode
{
    public const string Type = "app.nocodb";

    public NocoDbConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<NocoDbConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new NocoDbService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "NocoDB",
            "Lists, reads, adds, upserts, changes and deletes the records of a NocoDB table, and lists its bases and tables. Uses no AI model and no tokens.",
            "app.spreadsheets",
            whenToUse: "To keep a NocoDB table from a workflow. To start something when a record is added or changes, use NocoDB's triggers.",
            example: "operation: record.list, base: p_abc, table: m_xyz, where: (Status,eq,Lead)"
        );
        DefineIcon(NodeIcon.Material(0xf0798, "#4351e8"));
    }
}

public sealed class NocoDbConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<NocoDbConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.nocodb", new NocoDbService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xf0798, "#4351e8"));

public sealed class CodaConnectorNode : ConnectorNode
{
    public const string Type = "app.coda";

    public CodaConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<CodaConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new CodaService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Coda",
            "Lists, reads, adds or updates by key columns, changes and deletes the rows of a Coda table, pushes a row's button, and lists docs and tables. Uses no AI model and no tokens.",
            "app.spreadsheets",
            whenToUse: "To keep a table of a Coda doc from a workflow: a row added or updated, a button pushed.",
            example: "operation: row.upsert, doc: AbCDeFGH, table: Leads, values: {\"Email\": \"anna@acme.co\"}, key_columns: Email"
        );
        DefineIcon(NodeIcon.Material(0xe2e9, "#f46a54"));
    }
}

public sealed class CodaConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<CodaConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.coda", new CodaService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe2e9, "#f46a54"));

public sealed class SmartSuiteConnectorNode : ConnectorNode
{
    public const string Type = "app.smartsuite";

    public SmartSuiteConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<SmartSuiteConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new SmartSuiteService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "SmartSuite",
            "Lists with a filter, reads, adds, changes and deletes the records of a SmartSuite table, and lists its solutions and tables. Uses no AI model and no tokens.",
            "app.spreadsheets",
            whenToUse: "To keep a SmartSuite table from a workflow. To start something when a record is added or changes, use SmartSuite's triggers.",
            example: "operation: record.create, table: 64ab..., fields: {\"title\": \"Anna\"}"
        );
        DefineIcon(NodeIcon.Material(0xe6af, "#ff5757"));
    }
}

public sealed class SmartSuiteConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<SmartSuiteConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.smartsuite", new SmartSuiteService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe6af, "#ff5757"));

public sealed class PostHogConnectorNode : ConnectorNode
{
    public const string Type = "app.posthog";

    public PostHogConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<PostHogConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new PostHogService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "PostHog",
            "Runs HogQL queries on PostHog's events and persons, lists insights, persons and feature flags, evaluates flags for a person, and captures events. Uses no AI model and no tokens.",
            "app.analytics",
            whenToUse: "To read a product's usage from a workflow, or have an agent answer questions on it with HogQL. To start something when an event is captured, use PostHog's trigger.",
            example: "operation: query.hogql, query: SELECT event, count() FROM events WHERE timestamp > now() - INTERVAL 7 DAY GROUP BY event"
        );
        DefineIcon(NodeIcon.Material(0xe347, "#1d4aff"));
    }
}

public sealed class PostHogConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<PostHogConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.posthog", new PostHogService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe347, "#1d4aff"));

public sealed class MixpanelConnectorNode : ConnectorNode
{
    public const string Type = "app.mixpanel";

    public MixpanelConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<MixpanelConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new MixpanelService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Mixpanel",
            "Counts and segments Mixpanel events, reads saved Insights reports and funnels, finds people's profiles and their activity, imports events and sets profile properties. Uses no AI model and no tokens.",
            "app.analytics",
            whenToUse: "To read a product's usage in Mixpanel from a workflow, or to send it events and profile properties.",
            example: "operation: event.counts, event: Signed up, unit: week"
        );
        DefineIcon(NodeIcon.Material(0xe0cc, "#7856ff"));
    }
}

public sealed class MixpanelConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<MixpanelConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.mixpanel", new MixpanelService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe0cc, "#7856ff"));

public sealed class PlausibleConnectorNode : ConnectorNode
{
    public const string Type = "app.plausible";

    public PlausibleConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<PlausibleConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new PlausibleService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Plausible",
            "Reads a site's Plausible stats (visitors, pageviews, bounce rate, broken down by page, source or country), its visitors now and its sites, and sends events. Uses no AI model and no tokens.",
            "app.analytics",
            whenToUse: "To report a website's traffic from a workflow: a weekly summary, the top pages, where visitors come from.",
            example: "operation: stats.query, site_id: acme.co, date_range: 7d, dimensions: visit:source"
        );
        DefineIcon(NodeIcon.Material(0xe4f9, "#5850ec"));
    }
}

public sealed class PlausibleConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<PlausibleConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.plausible", new PlausibleService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe4f9, "#5850ec"));

public sealed class AmplitudeConnectorNode : ConnectorNode
{
    public const string Type = "app.amplitude";

    public AmplitudeConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<AmplitudeConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new AmplitudeService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Amplitude",
            "Counts and segments Amplitude events, counts active users, reads saved charts, finds users and their activity, sends events and sets user properties. Uses no AI model and no tokens.",
            "app.analytics",
            whenToUse: "To read a product's usage in Amplitude from a workflow, or to send it events and user properties.",
            example: "operation: event.segmentation, event_type: Signup, metric: uniques, interval: 7"
        );
        DefineIcon(NodeIcon.Material(0xe083, "#1e61f0"));
    }
}

public sealed class AmplitudeConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<AmplitudeConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.amplitude", new AmplitudeService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe083, "#1e61f0"));

public sealed class UmamiConnectorNode : ConnectorNode
{
    public const string Type = "app.umami";

    public UmamiConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<UmamiConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new UmamiService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Umami",
            "Reads a website's Umami stats (pageviews, visitors, visits, bounces, time), its pageviews by day, its top pages, sources or countries and its visitors now, and sends events. Uses no AI model and no tokens.",
            "app.analytics",
            whenToUse: "To report a website's traffic from a workflow, on Umami Cloud or an Umami of your own.",
            example: "operation: stats.metrics, website_id: 4fb7..., type: referrer"
        );
        DefineIcon(NodeIcon.Material(0xe4c3, "#2c2c2c"));
    }
}

public sealed class UmamiConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<UmamiConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.umami", new UmamiService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe4c3, "#2c2c2c"));

public sealed class AcuityConnectorNode : ConnectorNode
{
    public const string Type = "app.acuity";

    public AcuityConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<AcuityConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new AcuityService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Acuity Scheduling",
            "Lists Acuity Scheduling's appointment types and calendars, finds free times, lists, reads, books, reschedules and cancels appointments, and finds and adds clients. Uses no AI model and no tokens.",
            "app.calendar",
            whenToUse: "To let an agent book, move or cancel a client's appointment, or to follow the day's appointments from a workflow. To start something when an appointment is booked, rescheduled or canceled, use Acuity's triggers.",
            example: "operation: availability.times, appointment_type_id: 123, date: 2026-12-10"
        );
        DefineIcon(NodeIcon.Material(0xe23f, "#315b7d"));
    }
}

public sealed class AcuityConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<AcuityConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.acuity", new AcuityService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe23f, "#315b7d"));

public sealed class SimplyBookConnectorNode : ConnectorNode
{
    public const string Type = "app.simplybook";

    public SimplyBookConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<SimplyBookConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new SimplyBookService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "SimplyBook.me",
            "Lists SimplyBook.me's services and providers, finds free slots, lists, reads, books, reschedules and cancels bookings, and finds and adds clients. Uses no AI model and no tokens.",
            "app.calendar",
            whenToUse: "To book, move or cancel a client's booking from a workflow or an agent. To start something when a booking is made, changed or canceled, use SimplyBook.me's triggers.",
            example: "operation: booking.create, service_id: 1, provider_id: 2, start: 2026-12-10 14:00, client_email: anna@acme.co"
        );
        DefineIcon(NodeIcon.Material(0xe0f0, "#0a8dcf"));
    }
}

public sealed class SimplyBookConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<SimplyBookConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.simplybook", new SimplyBookService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe0f0, "#0a8dcf"));

public sealed class SetmoreConnectorNode : ConnectorNode
{
    public const string Type = "app.setmore";

    public SetmoreConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<SetmoreConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new SetmoreService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Setmore",
            "Lists Setmore's services and staff, finds free slots, lists, reads, books, reschedules and cancels bookings, and lists and adds customers. Uses no AI model and no tokens.",
            "app.calendar",
            whenToUse: "To book, move or cancel an appointment in Setmore from a workflow or an agent.",
            example: "operation: availability.slots, staff_id: r123, service_id: s456, from: 2026-12-10T08:00:00+01:00, to: 2026-12-10T20:00:00+01:00, timezone: Europe/Paris"
        );
        DefineIcon(NodeIcon.Material(0xf06bb, "#2b78e4"));
    }
}

public sealed class SetmoreConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<SetmoreConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.setmore", new SetmoreService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xf06bb, "#2b78e4"));

public sealed class YouCanBookMeConnectorNode : ConnectorNode
{
    public const string Type = "app.youcanbookme";

    public YouCanBookMeConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<YouCanBookMeConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new YouCanBookMeService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "YouCanBookMe",
            "Lists YouCanBookMe's booking pages, finds their free slots and books one, and finds, reads, reschedules and cancels bookings. Uses no AI model and no tokens.",
            "app.calendar",
            whenToUse: "To book a slot of a booking page for someone, or follow the bookings, from a workflow or an agent. To start something when a booking is made, rescheduled or cancelled, use YouCanBookMe's triggers.",
            example: "operation: booking.slots, subdomain: acme, timezone: Europe/Paris"
        );
        DefineIcon(NodeIcon.Material(0xf04f5, "#f45d48"));
    }
}

public sealed class YouCanBookMeConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<YouCanBookMeConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.youcanbookme", new YouCanBookMeService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xf04f5, "#f45d48"));

public sealed class ZohoBookingsConnectorNode : ConnectorNode
{
    public const string Type = "app.zohobookings";

    public ZohoBookingsConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<ZohoBookingsConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new ZohoBookingsService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Zoho Bookings",
            "Lists Zoho Bookings' workspaces, services and staff, finds free times, finds, reads, books and reschedules appointments, and cancels them or marks them completed or no-show. Uses no AI model and no tokens.",
            "app.calendar",
            whenToUse: "To book, move or cancel an appointment in Zoho Bookings from a workflow or an agent.",
            example: "operation: availability.slots, service_id: 4000000012345, staff_id: 4000000067890, date: 2026-12-10"
        );
        DefineIcon(NodeIcon.Material(0xe485, "#e42527"));
    }
}

public sealed class ZohoBookingsConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<ZohoBookingsConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.zohobookings", new ZohoBookingsService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe485, "#e42527"));

public sealed class PrestaShopConnectorNode : ConnectorNode
{
    public const string Type = "app.prestashop";

    public PrestaShopConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<PrestaShopConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new PrestaShopService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "PrestaShop",
            "Lists and reads PrestaShop's orders and their lines, moves an order to another status, lists products, reads and sets their stock, and finds customers. Uses no AI model and no tokens.",
            "app.ecommerce",
            whenToUse: "To follow a PrestaShop shop's orders from a workflow or an agent: mark them shipped, check or set a product's stock, find a customer.",
            example: "operation: order.set_status, order_id: 1024, state_id: 4"
        );
        DefineIcon(NodeIcon.Material(0xe60c, "#df0067"));
    }
}

public sealed class PrestaShopConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<PrestaShopConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.prestashop", new PrestaShopService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe60c, "#df0067"));

public sealed class BigCommerceConnectorNode : ConnectorNode
{
    public const string Type = "app.bigcommerce";

    public BigCommerceConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<BigCommerceConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new BigCommerceService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "BigCommerce",
            "Lists and reads BigCommerce's orders and their lines, changes an order's status, lists and updates products and variants (price, stock, visibility), and finds and adds customers. Uses no AI model and no tokens.",
            "app.ecommerce",
            whenToUse: "To handle a BigCommerce store's orders, stock and customers from a workflow or an agent. To start something when an order is placed or changes status, or a customer is added, use BigCommerce's triggers.",
            example: "operation: order.list, status_id: 11"
        );
        DefineIcon(NodeIcon.Material(0xe59c, "#34313f"));
    }
}

public sealed class BigCommerceConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<BigCommerceConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.bigcommerce", new BigCommerceService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe59c, "#34313f"));

public sealed class PolarConnectorNode : ConnectorNode
{
    public const string Type = "app.polar";

    public PolarConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<PolarConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new PolarService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Polar",
            "Lists Polar's products, orders, customers, subscriptions and discounts, refunds orders, cancels subscriptions, adds customers and discounts, and makes checkout links. Uses no AI model and no tokens.",
            "app.ecommerce",
            whenToUse: "To sell digital products and subscriptions through Polar from a workflow or an agent: send a checkout link, refund an order, cancel a subscription. To start something when an order is paid or refunded, or a subscription starts or is canceled, use Polar's triggers.",
            example: "operation: checkout.create, product_ids: 3f1c2a9e-1d2b-4c5d-8e9f-0a1b2c3d4e5f, customer_email: anna@acme.co"
        );
        DefineIcon(NodeIcon.Material(0xe0ee, "#0062ff"));
    }
}

public sealed class PolarConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<PolarConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.polar", new PolarService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe0ee, "#0062ff"));

public sealed class PaddleConnectorNode : ConnectorNode
{
    public const string Type = "app.paddle";

    public PaddleConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<PaddleConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new PaddleService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Paddle",
            "Lists and adds Paddle's products, prices and customers, lists subscriptions and pauses, resumes or cancels them, lists transactions and gives their invoices, and refunds them. Uses no AI model and no tokens.",
            "app.payments",
            whenToUse: "To handle a software business's Paddle billing from a workflow or an agent: find a customer's subscription, pause or cancel it, send an invoice, refund a payment. To start something when a payment completes or fails, or a subscription starts or ends, use Paddle's triggers.",
            example: "operation: subscription.cancel, subscription_id: sub_01h04vsc0qhwtsbsxh3422wjs4, effective_from: next_billing_period"
        );
        DefineIcon(NodeIcon.Material(0xe482, "#e5b800"));
    }
}

public sealed class PaddleConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<PaddleConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.paddle", new PaddleService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe482, "#e5b800"));

public sealed class GumroadConnectorNode : ConnectorNode
{
    public const string Type = "app.gumroad";

    public GumroadConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<GumroadConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new GumroadService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Gumroad",
            "Lists and reads Gumroad's products, sales and subscribers, publishes or unpublishes products, refunds sales and marks them shipped, checks, enables and disables license keys, and lists and makes offer codes. Uses no AI model and no tokens.",
            "app.ecommerce",
            whenToUse: "To follow a creator's Gumroad sales from a workflow or an agent: check a license key, refund a sale, make an offer code. To start something when a sale is made or refunded, or a membership is cancelled or ends, use Gumroad's triggers.",
            example: "operation: license.verify, product_id: YOUR_PRODUCT_ID, license_key: XXXXXXXX-XXXXXXXX-XXXXXXXX-XXXXXXXX"
        );
        DefineIcon(NodeIcon.Material(0xe570, "#ff90e8"));
    }
}

public sealed class GumroadConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<GumroadConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.gumroad", new GumroadService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe570, "#ff90e8"));

public sealed class BlueskyConnectorNode : ConnectorNode
{
    public const string Type = "app.bluesky";

    public BlueskyConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<BlueskyConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new BlueskyService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Bluesky",
            "Posts on Bluesky (links, hashtags and mentions made clickable, an image, a reply), deletes, likes and reposts posts, follows accounts, and reads feeds, search, profiles and notifications. Uses no AI model and no tokens.",
            "app.social",
            whenToUse: "To post on a Bluesky account from a workflow or an agent, or to follow what is said there: an account's posts, a search, the notifications.",
            example: "operation: post.create, text: Our new guide is out: https://acme.co/guide #automation"
        );
        DefineIcon(NodeIcon.Material(0xe16f, "#1185fe"));
    }
}

public sealed class BlueskyConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<BlueskyConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.bluesky", new BlueskyService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe16f, "#1185fe"));

public sealed class MastodonConnectorNode : ConnectorNode
{
    public const string Type = "app.mastodon";

    public MastodonConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<MastodonConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new MastodonService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Mastodon",
            "Posts on Mastodon (with an image, a content warning, a visibility, as a reply or later), deletes, favourites and boosts posts, follows accounts, and reads timelines, hashtags, notifications and search. Uses no AI model and no tokens.",
            "app.social",
            whenToUse: "To post on a Mastodon account from a workflow or an agent, or to follow its notifications, a hashtag or a search.",
            example: "operation: status.create, status: Our new guide is out: https://acme.co/guide, visibility: public"
        );
        DefineIcon(NodeIcon.Material(0xe2c3, "#6364ff"));
    }
}

public sealed class MastodonConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<MastodonConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.mastodon", new MastodonService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe2c3, "#6364ff"));

public sealed class LinkedInConnectorNode : ConnectorNode
{
    public const string Type = "app.linkedin";

    public LinkedInConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<LinkedInConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new LinkedInService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "LinkedIn",
            "Posts on a member's LinkedIn profile (text, a link, an image), comments on posts, deletes the member's posts, and reads their profile. Uses no AI model and no tokens.",
            "app.social",
            whenToUse: "To post on your own LinkedIn profile from a workflow or an agent: an article shared, news announced, a comment.",
            example: "operation: post.create, text: We just published our guide., link: https://acme.co/guide, link_title: The guide"
        );
        DefineIcon(NodeIcon.Material(0xe6f2, "#0a66c2"));
    }
}

public sealed class LinkedInConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<LinkedInConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.linkedin", new LinkedInService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe6f2, "#0a66c2"));

public sealed class YouTubeConnectorNode : ConnectorNode
{
    public const string Type = "app.youtube";

    public YouTubeConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<YouTubeConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new YouTubeService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "YouTube",
            "Reads YouTube channels and their videos, videos with their statistics, searches videos, and lists comments and playlists. Uses no AI model and no tokens.",
            "app.social",
            whenToUse: "To follow channels and videos from a workflow or an agent: a channel's latest videos, a video's views and comments, a search. To start something when a channel publishes a video, use YouTube's trigger.",
            example: "operation: channel.videos, channel: @acme"
        );
        DefineIcon(NodeIcon.Material(0xe5c3, "#ff0000"));
    }
}

public sealed class YouTubeConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<YouTubeConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.youtube", new YouTubeService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe5c3, "#ff0000"));

public sealed class GhostConnectorNode : ConnectorNode
{
    public const string Type = "app.ghost";

    public GhostConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<GhostConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new GhostService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Ghost",
            "Writes, updates, publishes, schedules and deletes Ghost posts (also emailed as a newsletter), finds, adds and updates members, lists newsletters, and uploads images. Uses no AI model and no tokens.",
            "app.cms",
            whenToUse: "To publish a blog post or a newsletter on a Ghost site from a workflow or an agent, or to add members. To start something when a post is published or a member joins, use Ghost's triggers.",
            example: "operation: post.create, title: Our December news, html: <p>Hello!</p>, status: draft"
        );
        DefineIcon(NodeIcon.Material(0xe0a2, "#738a94"));
    }
}

public sealed class GhostConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<GhostConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.ghost", new GhostService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe0a2, "#738a94"));

public sealed class FacebookPagesConnectorNode : ConnectorNode
{
    public const string Type = "app.facebook_pages";

    public FacebookPagesConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<FacebookPagesConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new FacebookPagesService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Facebook Pages",
            "Posts on a Facebook Page (text, a link, photos, a video, scheduled), lists, reads, updates and deletes its posts, reads, answers, hides and deletes their comments, reads the leads of its lead ads forms, and reads the Page's and posts' insights. Uses no AI model and no tokens.",
            "app.social",
            whenToUse: "To post on your Facebook Page from a workflow or an agent, to answer and moderate its comments, to send the leads of your lead ads to a CRM, or to report on the Page's figures.",
            example: "operation: post.create, message: Our December news are out!, link: https://acme.co/news"
        );
        DefineIcon(NodeIcon.Material(0xe255, "#1877f2"));
    }
}

public sealed class FacebookPagesConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<FacebookPagesConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.facebook_pages", new FacebookPagesService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe255, "#1877f2"));

public sealed class InstagramConnectorNode : ConnectorNode
{
    public const string Type = "app.instagram";

    public InstagramConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<InstagramConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new InstagramService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Instagram",
            "Posts a photo, a reel, a story or a carousel on an Instagram professional account, lists and reads its posts, reads, answers, hides and deletes their comments, and reads the account's and posts' insights. Uses no AI model and no tokens.",
            "app.social",
            whenToUse: "To post on your Instagram professional account from a workflow or an agent, to answer and moderate its comments, or to report on its figures.",
            example: "operation: media.publish, kind: IMAGE, media_url: https://acme.co/photo.jpg, caption: Hello #acme"
        );
        DefineIcon(NodeIcon.Material(0xe4b6, "#e1306c"));
    }
}

public sealed class InstagramConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<InstagramConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.instagram", new InstagramService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe4b6, "#e1306c"));

public sealed class ThreadsConnectorNode : ConnectorNode
{
    public const string Type = "app.threads";

    public ThreadsConnectorNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<ThreadsConnectorNode> logger, IConfiguration? configuration = null)
        : base(Type, new ThreadsService(credentialsService, httpClientFactory, logger, configuration))
    {
        DefineMetadata(
            "Threads",
            "Posts on Threads (text, a photo or a video, a link, a reply), lists, reads and deletes the account's posts with their insights, and lists and hides their replies. Uses no AI model and no tokens.",
            "app.social",
            whenToUse: "To post on your Threads account from a workflow or an agent, or to follow and moderate its replies.",
            example: "operation: post.create, text: Our new guide is out., link: https://acme.co/guide"
        );
        DefineIcon(NodeIcon.Material(0xe081, "#000000"));
    }
}

public sealed class ThreadsConnectorToolNode(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger<ThreadsConnectorToolNode> logger, IConfiguration? configuration = null)
    : ConnectorToolNode("ai.tools.app.threads", new ThreadsService(credentialsService, httpClientFactory, logger, configuration), NodeIcon.Material(0xe081, "#000000"));
