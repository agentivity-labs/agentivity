using System.Text.Json.Nodes;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>What the email services share: a list given as text, and an error said by its message.</summary>
public static class EmailConnectors
{
    public static string[] Split(string values) => values.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public static JsonArray List(string values) => new([.. Split(values).Select(v => (JsonNode)v)]);
}

/// <summary>Resend (read 2026-11-11): emails sent one by one, read, and the team's contacts. Ten calls a second per team.</summary>
public static class ResendOperations
{
    public const string TemplateId = "resend";

    private static readonly ConnectorPagination Pages = new("data", string.Empty, "after", "limit", 100) { CursorFromLastItem = "id", HasMorePath = "has_more" };
    private static readonly ConnectorField Contact = new("contact", "The contact: its ID or its email address", Place: ConnectorFieldPlace.Path) { Required = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "resend",
        DisplayName = "Resend",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.resend.com",

        // Resend refuses a call without a User-Agent.
        Headers = new Dictionary<string, string> { ["User-Agent"] = "Agentivity" },
        ConnectionTest = new ConnectorSessionTest("domains", answer => $"Connected to Resend: {(answer?["data"] as JsonArray)?.Count ?? 0} sending domains."),
        Failure = Failure,
        Resources =
        [
            new ConnectorResource(
                "email",
                "Email",
                [
                    new ConnectorOperation
                    {
                        Id = "send",
                        Label = "Send",
                        Description = "Sends an email from an address of a domain checked in Resend, as HTML or plain text.",
                        Method = HttpMethod.Post,
                        Path = "emails",
                        Fields =
                        [
                            new ConnectorField("from", "The sender: an address of a domain checked in Resend, with a name if wanted: Acme <hello@acme.co>") { Required = true },
                            new ConnectorField("to", "The recipients' email addresses, separated by commas, 50 at most", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("subject", "The subject") { Required = true },
                            new ConnectorField("html", "The email in HTML", ConnectorFieldKind.LongText),
                            new ConnectorField("text", "The email as plain text; made from the HTML when empty", ConnectorFieldKind.LongText),
                            new ConnectorField("reply_to", "The address replies go to"),
                            new ConnectorField("cc", "Copies to, separated by commas", Place: ConnectorFieldPlace.None),
                            new ConnectorField("bcc", "Hidden copies to, separated by commas", Place: ConnectorFieldPlace.None),
                            new ConnectorField("scheduled_at", "When to send it, if later: 2026-11-12T09:00:00Z"),
                            new ConnectorField("attachments", "Files sent with the email: a PDF a step made, photos", ConnectorFieldKind.Files, ConnectorFieldPlace.None),
                        ],
                        Attachments = new ConnectorAttachments(
                            "attachments",
                            Agentivity.Infrastructure.Workflow.Catalog.Services.Communication.EmailAttachments.Resend,
                            (body, files) => body["attachments"] = new JsonArray([.. files.Select(f => (JsonNode)new JsonObject { ["filename"] = f.Name, ["content"] = Convert.ToBase64String(f.Bytes), ["content_type"] = f.MimeType })])
                        ),
                        ShapeBody = (call, body) =>
                        {
                            body["to"] = EmailConnectors.List(call.Inputs.Require("to"));
                            if (call.Inputs.Text("cc") is { } cc)
                                body["cc"] = EmailConnectors.List(cc);
                            if (call.Inputs.Text("bcc") is { } bcc)
                                body["bcc"] = EmailConnectors.List(bcc);
                            return body["html"] is not null || body["text"] is not null ? body : throw new ConnectorException("The email needs an HTML version or a text.");
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "get",
                        Label = "Read",
                        Description = "Reads an email sent: its recipients, its subject and what happened to it last (delivered, opened, bounced).",
                        Path = "emails/{email_id}",
                        Fields = [new ConnectorField("email_id", "The email's ID, as Resend gave it when it was sent", Place: ConnectorFieldPlace.Path) { Required = true }],
                    },
                ]
            ),
            new ConnectorResource(
                "contact",
                "Contact",
                [
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Adds a contact.",
                        Method = HttpMethod.Post,
                        Path = "contacts",
                        Fields =
                        [
                            new ConnectorField("email", "The contact's email address") { Required = true },
                            new ConnectorField("first_name", "The first name"),
                            new ConnectorField("last_name", "The last name"),
                            new ConnectorField("unsubscribed", "Unsubscribed from every email", ConnectorFieldKind.Boolean),
                        ],
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a contact.", Path = "contacts/{contact}", Fields = [Contact] },
                    new ConnectorOperation
                    {
                        Id = "update",
                        Label = "Update",
                        Description = "Changes a contact. What is left empty stays as it is.",
                        Method = HttpMethod.Patch,
                        Path = "contacts/{contact}",
                        Fields = [Contact, new ConnectorField("first_name", "The first name"), new ConnectorField("last_name", "The last name"), new ConnectorField("unsubscribed", "Unsubscribed from every email", ConnectorFieldKind.Boolean)],
                    },
                    new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the contacts.", Path = "contacts", Pagination = Pages },
                    new ConnectorOperation { Id = "delete", Label = "Delete", Description = "Deletes a contact.", Method = HttpMethod.Delete, Path = "contacts/{contact}", Fields = [Contact] },
                ]
            ),
        ],
    };

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300 || reply.Json is not JsonObject answer)
            return null;
        string? said = ConnectorJson.Text(answer["message"]);
        return reply.Status switch
        {
            401 or 403 when ConnectorJson.Text(answer["name"]) is "missing_api_key" or "invalid_api_key" or "restricted_api_key" => $"Resend refused the key: {said}",
            _ => said is null ? null : $"Resend: {said}",
        };
    }
}

/// <summary>
/// MailerLite's API (read 2026-11-11, campaigns 2026-12-02): subscribers, made or updated by email, and their groups; campaigns made
/// with their HTML, sent, scheduled or canceled; the segments. 120 calls a minute. MailerLite has no test email by API.
/// </summary>
public static class MailerLiteOperations
{
    public const string TemplateId = "mailerlite";

    private const string Groups = "groups";

    private static readonly ConnectorField SubscriberId = new("subscriber_id", "The subscriber's ID, as MailerLite gives it", Place: ConnectorFieldPlace.Path) { Required = true };
    private static readonly ConnectorField Group = new("group", "The group", Place: ConnectorFieldPlace.Path) { Required = true, List = Groups };
    private static readonly ConnectorField Campaign = new("campaign_id", "The campaign: its ID", Place: ConnectorFieldPlace.Path) { Required = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "mailerlite",
        DisplayName = "MailerLite",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://connect.mailerlite.com/api",
        Headers = new Dictionary<string, string> { ["Accept"] = "application/json" },
        ConnectionTest = new ConnectorSessionTest("subscribers?limit=0", answer => $"Connected to MailerLite: {ConnectorJson.Text(answer?["total"]) ?? "0"} subscribers."),
        Failure = Failure,
        Lists =
        [
            new ConnectorList
            {
                Id = Groups,
                Path = "groups",
                Pagination = new ConnectorPagination("data", string.Empty, "page", "limit", 100) { PageNumber = true },
                ValuePath = "id",
                Label = item => ConnectorJson.Text(item["name"]),
            },
        ],
        Resources =
        [
            new ConnectorResource(
                "subscriber",
                "Subscriber",
                [
                    new ConnectorOperation
                    {
                        Id = "upsert",
                        Label = "Create or update",
                        Description = "Updates the subscriber with this email address, or adds it, and puts it in groups. Fields left out keep their value.",
                        Method = HttpMethod.Post,
                        Path = "subscribers",
                        Fields =
                        [
                            new ConnectorField("email", "The subscriber's email address") { Required = true },
                            new ConnectorField("fields", "The subscriber's fields, by MailerLite name: {\"name\": \"Anna\", \"company\": \"Acme\"}", ConnectorFieldKind.Json),
                            new ConnectorField("groups", "The groups to put it in: their IDs, separated by commas", Place: ConnectorFieldPlace.None) { List = Groups },
                            new ConnectorField("status", "Its status", ConnectorFieldKind.Choice) { Choices = [("active", "Active"), ("unsubscribed", "Unsubscribed"), ("unconfirmed", "Unconfirmed")] },
                        ],
                        ShapeBody = (call, body) =>
                        {
                            if (call.Inputs.Text("groups") is { } groups)
                                body["groups"] = EmailConnectors.List(groups);
                            return body;
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "get",
                        Label = "Read",
                        Description = "Reads a subscriber by ID or email address.",
                        Path = "subscribers/{subscriber}",
                        Fields = [new ConnectorField("subscriber", "The subscriber: its ID or its email address", Place: ConnectorFieldPlace.Path) { Required = true }],
                    },
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the subscribers, all or those with a status.",
                        Path = "subscribers",
                        Fields = [new ConnectorField("with_status", "Only the subscribers with this status", ConnectorFieldKind.Choice, ConnectorFieldPlace.Query) { Target = "filter[status]", Choices = [("active", "Active"), ("unsubscribed", "Unsubscribed"), ("unconfirmed", "Unconfirmed"), ("bounced", "Bounced"), ("junk", "Junk")] }],
                        Pagination = new ConnectorPagination("data", "meta.next_cursor", "cursor", "limit", 100),
                    },
                    new ConnectorOperation { Id = "delete", Label = "Delete", Description = "Removes a subscriber from the account; MailerLite keeps its data.", Method = HttpMethod.Delete, Path = "subscribers/{subscriber_id}", Fields = [SubscriberId] },
                    new ConnectorOperation { Id = "forget", Label = "Forget", Description = "Deletes a subscriber and its data for good, within 30 days, as the GDPR asks.", Method = HttpMethod.Post, Path = "subscribers/{subscriber_id}/forget", Fields = [SubscriberId] },
                ]
            ),
            new ConnectorResource(
                "group",
                "Group",
                [
                    new ConnectorOperation { Id = "add", Label = "Add a subscriber", Description = "Puts a subscriber in a group.", Method = HttpMethod.Post, Path = "subscribers/{subscriber_id}/groups/{group}", Fields = [SubscriberId, Group] },
                    new ConnectorOperation { Id = "remove", Label = "Remove a subscriber", Description = "Takes a subscriber out of a group.", Method = HttpMethod.Delete, Path = "subscribers/{subscriber_id}/groups/{group}", Fields = [SubscriberId, Group] },
                ]
            ),
            new ConnectorResource(
                "campaign",
                "Campaign",
                [
                    new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the campaigns with a status: drafts, ready (scheduled) or sent, with their numbers once sent.", Path = "campaigns", Fields = [new ConnectorField("with_status", "Which ones", ConnectorFieldKind.Choice, ConnectorFieldPlace.Query) { Target = "filter[status]", DefaultValue = "sent", Choices = [("draft", "Drafts"), ("ready", "Scheduled"), ("sent", "Sent")] }], Pagination = new ConnectorPagination("data", string.Empty, "page", "limit", 100) { PageNumber = true } },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a campaign: its status, schedule, groups, and its opens, clicks and unsubscribes once sent.", Path = "campaigns/{campaign_id}", Fields = [Campaign], ResultPath = "data" },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Makes a draft campaign for groups (or segments), with its subject, sender and HTML content. Nothing is sent: send it or schedule it next. MailerLite takes HTML content on some plans only.",
                        Fields =
                        [
                            new ConnectorField("name", "Its name in MailerLite", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("subject", "The subject line", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("from_name", "The sender's name", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("from", "The sender's address: verified in MailerLite", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("html", "The email, in HTML", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("groups", "The groups it goes to: their IDs, separated by commas", Place: ConnectorFieldPlace.None) { List = Groups },
                            new ConnectorField("segments", "Or the segments it goes to: their IDs, separated by commas (then the groups are not used)", Place: ConnectorFieldPlace.None),
                        ],
                        Run = async (call, ct) =>
                        {
                            JsonObject campaign = new()
                            {
                                ["name"] = call.Inputs.Require("name"),
                                ["type"] = "regular",
                                ["emails"] = new JsonArray(new JsonObject { ["subject"] = call.Inputs.Require("subject"), ["from_name"] = call.Inputs.Require("from_name"), ["from"] = call.Inputs.Require("from"), ["content"] = call.Inputs.Require("html") }),
                            };
                            if (call.Inputs.Text("groups") is { } groups)
                                campaign["groups"] = EmailConnectors.List(groups);
                            if (call.Inputs.Text("segments") is { } segments)
                                campaign["segments"] = EmailConnectors.List(segments);
                            if (campaign["groups"] is null && campaign["segments"] is null)
                                throw new ConnectorException("Give the groups or the segments the campaign goes to.");
                            JsonNode? made = await call.Session.SendAsync(HttpMethod.Post, "campaigns", null, campaign, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(made?["data"]?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "send",
                        Label = "Send now",
                        Description = "Sends a draft campaign now to its groups or segments. It cannot be called back once sending.",
                        Fields = [Campaign],
                        Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, $"campaigns/{CampaignId(call)}/schedule", null, new JsonObject { ["delivery"] = "instant" }, retryAll: false, ct).ConfigureAwait(false))?["data"]?.DeepClone(), 1),
                    },
                    new ConnectorOperation
                    {
                        Id = "schedule",
                        Label = "Schedule",
                        Description = "Schedules a draft campaign to its groups or segments, on a day and at a time of the account's time zone. It can be canceled until it starts.",
                        Fields = [Campaign, new ConnectorField("date", "The day: 2026-12-10", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("time", "The time: 09:30", Place: ConnectorFieldPlace.None) { Required = true }],
                        Run = async (call, ct) =>
                        {
                            string[] time = call.Inputs.Require("time").Split(':');
                            if (time.Length != 2 || !int.TryParse(time[0], out int hours) || !int.TryParse(time[1], out int minutes) || hours is < 0 or > 23 || minutes is < 0 or > 59)
                                throw new ConnectorException("Give the time as 09:30.");
                            JsonObject schedule = new() { ["date"] = call.Inputs.Require("date"), ["hours"] = hours.ToString("00", System.Globalization.CultureInfo.InvariantCulture), ["minutes"] = minutes.ToString("00", System.Globalization.CultureInfo.InvariantCulture) };
                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, $"campaigns/{CampaignId(call)}/schedule", null, new JsonObject { ["delivery"] = "scheduled", ["schedule"] = schedule }, retryAll: false, ct).ConfigureAwait(false))?["data"]?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation { Id = "cancel", Label = "Cancel", Description = "Takes a scheduled campaign back to draft, before it starts sending.", Method = HttpMethod.Post, Path = "campaigns/{campaign_id}/cancel", Fields = [Campaign], ResultPath = "data" },
                    new ConnectorOperation { Id = "delete", Label = "Delete", Description = "Deletes a campaign; one still sending is stopped first.", Method = HttpMethod.Delete, Path = "campaigns/{campaign_id}", Fields = [Campaign] },
                ]
            ),
            new ConnectorResource("segment", "Segment", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the segments: their ID, name and number of subscribers. Segments are made in MailerLite.", Path = "segments", ResultPath = "data" }]),
        ],
    };

    private static string CampaignId(ConnectorCall call) => Uri.EscapeDataString(call.Inputs.Require("campaign_id"));

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300 || reply.Status == 401 || reply.Json is not JsonObject answer)
            return null;
        string? said = ConnectorJson.Text(answer["message"]);
        string? first = (answer["errors"] as JsonObject)?.Select(e => ConnectorJson.Text((e.Value as JsonArray)?[0])).FirstOrDefault(m => m is not null);
        return said is null ? null : first is null ? $"MailerLite: {said}" : $"MailerLite: {first}";
    }
}

/// <summary>
/// Mailchimp's Marketing API (read 2026-11-11, campaigns 2026-12-02): the members of an audience, found by email address, their tags;
/// campaigns made with their HTML, checked, tested, sent or scheduled; the audiences' segments and tags.
/// </summary>
public static class MailchimpOperations
{
    public const string TemplateId = "mailchimp";

    private const string Audiences = "audiences";

    private static readonly ConnectorPagination Pages = new(string.Empty, string.Empty, "offset", "count", 1000) { Offset = true };
    private static readonly ConnectorField Audience = new("audience", "The audience (list)", Place: ConnectorFieldPlace.Path) { Required = true, List = Audiences };
    private static readonly ConnectorField Email = new("email", "The member's email address", Place: ConnectorFieldPlace.Path) { Required = true };
    private static readonly ConnectorField Campaign = new("campaign_id", "The campaign: its ID", Place: ConnectorFieldPlace.Path) { Required = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "mailchimp",
        DisplayName = "Mailchimp",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.mailchimp.com/3.0",
        ConnectionTest = new ConnectorSessionTest("ping", _ => "Connected to Mailchimp."),
        Failure = Failure,
        Lists =
        [
            new ConnectorList
            {
                Id = Audiences,
                Path = "lists",
                Pagination = Pages with { ItemsPath = "lists" },
                ValuePath = "id",
                Label = item => ConnectorJson.Text(item["name"]),
            },
        ],
        Resources =
        [
            new ConnectorResource(
                "member",
                "Member",
                [
                    new ConnectorOperation
                    {
                        Id = "upsert",
                        Label = "Create or update",
                        Description = "Updates the member with this email address, or adds it to the audience.",
                        Method = HttpMethod.Put,
                        Path = "lists/{audience}/members/{email}",
                        Fields =
                        [
                            Audience,
                            Email,
                            new ConnectorField("status_if_new", "The status of a new member: pending sends a confirmation email first", ConnectorFieldKind.Choice) { DefaultValue = "subscribed", Choices = [("subscribed", "Subscribed"), ("pending", "Pending confirmation"), ("unsubscribed", "Unsubscribed"), ("transactional", "Transactional")] },
                            new ConnectorField("merge_fields", "The member's fields, by merge tag: {\"FNAME\": \"Anna\", \"LNAME\": \"Martin\"}", ConnectorFieldKind.Json),
                            new ConnectorField("tags", "Tags to give it, separated by commas", Place: ConnectorFieldPlace.None),
                        ],
                        ShapeBody = (call, body) =>
                        {
                            body["email_address"] = call.Inputs.Require("email");
                            if (call.Inputs.Text("tags") is { } tags)
                                body["tags"] = EmailConnectors.List(tags);
                            return body;
                        },
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a member of an audience by email address.", Path = "lists/{audience}/members/{email}", Fields = [Audience, Email] },
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the members of an audience, all or those with a status.",
                        Path = "lists/{audience}/members",
                        Fields = [Audience, new ConnectorField("with_status", "Only the members with this status", ConnectorFieldKind.Choice, ConnectorFieldPlace.Query) { Target = "status", Choices = [("subscribed", "Subscribed"), ("unsubscribed", "Unsubscribed"), ("pending", "Pending"), ("cleaned", "Cleaned"), ("archived", "Archived")] }],
                        Pagination = Pages with { ItemsPath = "members" },
                    },
                    new ConnectorOperation
                    {
                        Id = "tag",
                        Label = "Tag",
                        Description = "Adds tags to a member, or takes them off.",
                        Method = HttpMethod.Post,
                        Path = "lists/{audience}/members/{email}/tags",
                        Fields =
                        [
                            Audience,
                            Email,
                            new ConnectorField("add_tags", "Tags to add, separated by commas", Place: ConnectorFieldPlace.None),
                            new ConnectorField("remove_tags", "Tags to take off, separated by commas", Place: ConnectorFieldPlace.None),
                        ],
                        ShapeBody = (call, _) =>
                        {
                            JsonArray tags = [];
                            foreach (string tag in EmailConnectors.Split(call.Inputs.Text("add_tags") ?? string.Empty))
                                tags.Add(new JsonObject { ["name"] = tag, ["status"] = "active" });
                            foreach (string tag in EmailConnectors.Split(call.Inputs.Text("remove_tags") ?? string.Empty))
                                tags.Add(new JsonObject { ["name"] = tag, ["status"] = "inactive" });
                            return tags.Count > 0 ? new JsonObject { ["tags"] = tags } : throw new ConnectorException("Give tags to add or to take off.");
                        },
                    },
                    new ConnectorOperation { Id = "archive", Label = "Archive", Description = "Archives a member: it leaves the audience and can be added back.", Method = HttpMethod.Delete, Path = "lists/{audience}/members/{email}", Fields = [Audience, Email] },
                    new ConnectorOperation
                    {
                        Id = "delete",
                        Label = "Delete for good",
                        Description = "Deletes a member and its personal data for good: it can never be imported again.",
                        Method = HttpMethod.Post,
                        Path = "lists/{audience}/members/{email}/actions/delete-permanent",
                        Fields = [Audience, Email],
                    },
                ]
            ),
            new ConnectorResource(
                "campaign",
                "Campaign",
                [
                    new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the campaigns, the newest first: their ID, title, subject, status and when they were sent.", Path = "campaigns", Fields = [new ConnectorField("sort_dir", "The order", ConnectorFieldKind.Choice, ConnectorFieldPlace.Query) { DefaultValue = "DESC", Choices = [("DESC", "Newest first"), ("ASC", "Oldest first")] }, new ConnectorField("with_status", "Only those with this status", ConnectorFieldKind.Choice, ConnectorFieldPlace.Query) { Target = "status", Choices = [("save", "Draft"), ("schedule", "Scheduled"), ("sending", "Sending"), ("sent", "Sent")] }], Pagination = Pages with { ItemsPath = "campaigns" } },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a campaign: its audience, subject, status, when it was sent, and its opens and clicks once sent.", Path = "campaigns/{campaign_id}", Fields = [Campaign] },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Makes a draft campaign for an audience (or one of its segments or tags), with its subject, sender and HTML content. Nothing is sent: send it, schedule it or test it next.",
                        Fields =
                        [
                            Audience with { Place = ConnectorFieldPlace.None },
                            new ConnectorField("subject", "The subject line", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("from_name", "The sender's name", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("reply_to", "The reply-to address: one of the audience's verified senders", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("html", "The email, in HTML", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("preview_text", "The preview text shown after the subject", Place: ConnectorFieldPlace.None),
                            new ConnectorField("title", "Its name in Mailchimp (the subject when empty)", Place: ConnectorFieldPlace.None),
                            new ConnectorField("segment_id", "Only this segment or tag of the audience: its ID (Segment, List)", ConnectorFieldKind.Number, ConnectorFieldPlace.None),
                        ],
                        Run = CreateCampaignAsync,
                    },
                    new ConnectorOperation { Id = "checklist", Label = "Check before sending", Description = "Says whether a campaign is ready to send, and what is missing or worth a look.", Path = "campaigns/{campaign_id}/send-checklist", Fields = [Campaign] },
                    new ConnectorOperation
                    {
                        Id = "test",
                        Label = "Send a test",
                        Description = "Sends a draft campaign as a test to a few addresses (six at most on the free plan), not to its audience.",
                        Fields = [Campaign, new ConnectorField("emails", "The addresses, separated by commas", Place: ConnectorFieldPlace.None) { Required = true }],
                        Run = async (call, ct) =>
                        {
                            await call.Session.SendAsync(HttpMethod.Post, $"campaigns/{CampaignId(call)}/actions/test", null, new JsonObject { ["test_emails"] = EmailConnectors.List(call.Inputs.Require("emails")), ["send_type"] = "html" }, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(new JsonObject { ["tested"] = true, ["campaign_id"] = call.Inputs.Require("campaign_id") }, 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "send",
                        Label = "Send now",
                        Description = "Sends a campaign now to its whole audience, or its segment. It cannot be called back once sending.",
                        Fields = [Campaign],
                        Run = async (call, ct) =>
                        {
                            await call.Session.SendAsync(HttpMethod.Post, $"campaigns/{CampaignId(call)}/actions/send", null, null, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(new JsonObject { ["sent"] = true, ["campaign_id"] = call.Inputs.Require("campaign_id") }, 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "schedule",
                        Label = "Schedule",
                        Description = "Schedules a campaign to its whole audience, or its segment, at a quarter-hour (:00, :15, :30, :45). It can be unscheduled until it starts.",
                        Fields = [Campaign, new ConnectorField("send_at", "When, in UTC: 2026-12-10T09:30:00Z", Place: ConnectorFieldPlace.None) { Required = true }],
                        Run = async (call, ct) =>
                        {
                            DateTimeOffset at = DateTimeOffset.TryParse(call.Inputs.Require("send_at"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out DateTimeOffset given) ? given.ToUniversalTime() : throw new ConnectorException("Give the time as 2026-12-10T09:30:00Z.");
                            if (at.Minute % 15 != 0 || at.Second != 0)
                                throw new ConnectorException("Mailchimp schedules on the quarter-hour only: :00, :15, :30 or :45.");
                            await call.Session.SendAsync(HttpMethod.Post, $"campaigns/{CampaignId(call)}/actions/schedule", null, new JsonObject { ["schedule_time"] = at.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture) }, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(new JsonObject { ["scheduled"] = true, ["campaign_id"] = call.Inputs.Require("campaign_id"), ["send_at"] = at.ToString("O", System.Globalization.CultureInfo.InvariantCulture) }, 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "unschedule",
                        Label = "Unschedule",
                        Description = "Takes a scheduled campaign back to draft, before it starts sending.",
                        Fields = [Campaign],
                        Run = async (call, ct) =>
                        {
                            await call.Session.SendAsync(HttpMethod.Post, $"campaigns/{CampaignId(call)}/actions/unschedule", null, null, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(new JsonObject { ["unscheduled"] = true, ["campaign_id"] = call.Inputs.Require("campaign_id") }, 1);
                        },
                    },
                ]
            ),
            new ConnectorResource("segment", "Segment", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists an audience's segments and tags: their ID, name, kind and number of members.", Path = "lists/{audience}/segments", Fields = [Audience], Pagination = Pages with { ItemsPath = "segments" } }]),
        ],
    };

    private static string CampaignId(ConnectorCall call) => Uri.EscapeDataString(call.Inputs.Require("campaign_id"));

    // A campaign is made, then given its content: Mailchimp takes them in two calls.
    private static async Task<ConnectorOutcome> CreateCampaignAsync(ConnectorCall call, CancellationToken ct)
    {
        JsonObject recipients = new() { ["list_id"] = call.Inputs.Require("audience") };
        if (call.Inputs.Number("segment_id") is { } segment)
            recipients["segment_opts"] = new JsonObject { ["saved_segment_id"] = segment };
        string subject = call.Inputs.Require("subject");
        JsonObject settings = new() { ["subject_line"] = subject, ["title"] = call.Inputs.Text("title") ?? subject, ["from_name"] = call.Inputs.Require("from_name"), ["reply_to"] = call.Inputs.Require("reply_to") };
        if (call.Inputs.Text("preview_text") is { } preview)
            settings["preview_text"] = preview;
        JsonNode? made = await call.Session.SendAsync(HttpMethod.Post, "campaigns", null, new JsonObject { ["type"] = "regular", ["recipients"] = recipients, ["settings"] = settings }, retryAll: false, ct).ConfigureAwait(false);
        string id = ConnectorJson.Text(made?["id"]) ?? throw new ConnectorException("Mailchimp made the campaign without giving its ID.");
        await call.Session.SendAsync(HttpMethod.Put, $"campaigns/{Uri.EscapeDataString(id)}/content", null, new JsonObject { ["html"] = call.Inputs.Require("html") }, retryAll: false, ct).ConfigureAwait(false);
        return new ConnectorOutcome(new JsonObject { ["campaign_id"] = id, ["web_id"] = made?["web_id"]?.DeepClone(), ["status"] = ConnectorJson.Text(made?["status"]) ?? "save", ["archive_url"] = ConnectorJson.Text(made?["archive_url"]) }, 1);
    }

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300 || reply.Json is not JsonObject answer)
            return null;
        string? title = ConnectorJson.Text(answer["title"]);
        string? detail = ConnectorJson.Text(answer["detail"]);
        return reply.Status == 401 ? "Mailchimp refused the API key. Copy it again from Account, Extras, API keys." : detail is null ? null : $"Mailchimp: {(title is null ? string.Empty : title + ". ")}{detail}";
    }
}

public sealed class ResendService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(ResendOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

public sealed class MailerLiteService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(MailerLiteOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

public sealed class MailchimpService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(MailchimpOperations.Definition, credentialsService, httpClientFactory, logger, configuration);
