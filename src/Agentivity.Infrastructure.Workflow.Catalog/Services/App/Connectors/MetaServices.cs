using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>
/// What Meta's APIs share (read 2026-12-02): pages of results by cursor, a post made in two times (a container, waited for, then
/// published), and failures said in error.message, with error.code 190 for a token no longer good. Each person uses an app of their
/// own, in development mode, on their own accounts: no review by Meta. No trigger: such an app is told only of what people with a role
/// on it do, not of the public's comments.
/// </summary>
public static class MetaGraph
{
    /// <summary>Every page of a list, by Meta's cursor, up to <paramref name="limit"/>: paging.next says when there is more.</summary>
    public static async Task<ConnectorOutcome> PagesAsync(ConnectorSession session, string path, Dictionary<string, string> query, int limit, CancellationToken ct)
    {
        JsonArray items = [];
        int wanted = Math.Min(limit, 5_000);
        while (true)
        {
            query["limit"] = Math.Min(100, wanted - items.Count).ToString(CultureInfo.InvariantCulture);
            JsonNode? page = await session.SendAsync(HttpMethod.Get, path, query, null, retryAll: true, ct).ConfigureAwait(false);
            foreach (JsonNode? item in page?["data"] as JsonArray ?? [])
                items.Add(item?.DeepClone());
            string? after = page?["paging"]?["next"] is null ? null : ConnectorJson.Text(page?["paging"]?["cursors"]?["after"]);
            if (after is null || items.Count >= wanted)
                return new ConnectorOutcome(items, items.Count, HasMore: after is not null);
            query["after"] = after;
        }
    }

    /// <summary>
    /// Waits until a container (a post being made) is ready: an image in seconds, a video in minutes, five at most, as Meta advises.
    /// </summary>
    public static async Task WaitReadyAsync(ConnectorSession session, string container, string statusField, TimeSpan? pause, CancellationToken ct)
    {
        DateTimeOffset until = DateTimeOffset.UtcNow.AddMinutes(5);
        while (true)
        {
            JsonNode? state = await session.SendAsync(HttpMethod.Get, Uri.EscapeDataString(container), new Dictionary<string, string> { ["fields"] = $"{statusField},error_message" }, null, retryAll: true, ct).ConfigureAwait(false);
            string? status = ConnectorJson.Text(state?[statusField]);
            if (status is "FINISHED" or "PUBLISHED")
                return;
            if (status is "ERROR" or "EXPIRED")
                throw new ConnectorException($"Meta could not make the post: {ConnectorJson.Text(state?["error_message"]) ?? status.ToLowerInvariant()}. Check the media's address is public, and its format.");
            if (DateTimeOffset.UtcNow > until)
                throw new ConnectorException("Meta is still processing the media after five minutes: the post was not published. Try again later.");
            await Task.Delay(pause ?? TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
        }
    }

    public static string? Failure(string service, ConnectorReply reply, string renewal)
    {
        JsonNode? error = reply.Json?["error"];
        if (reply.Status is >= 200 and < 300 && error is null)
            return null;
        string? said = ConnectorJson.Text(error?["error_user_msg"]) ?? ConnectorJson.Text(error?["message"]) ?? ConnectorJson.Text(reply.Json?["error_message"]);
        int code = error?["code"] is JsonValue value && value.TryGetValue(out int number) ? number : 0;
        return code switch
        {
            190 => $"{service} refused the token: it ended or was revoked. {renewal}",
            10 or (>= 200 and <= 299) => $"{service} says the token may not do this: give the app this permission, then make the token again{(said is null ? "" : $" ({said})")}.",
            4 or 17 or 32 or 613 => $"{service}'s limit of calls is reached for now. Try again later.",
            _ => said is null ? ConnectorJson.StatusMessage(service, reply) : $"{service}: {said}",
        };
    }

    public static int Limit(ConnectorCall call) => call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1);

    public static ConnectorOutcome One(JsonNode? answer) => new(answer?.DeepClone(), 1);
}

/// <summary>
/// A Facebook Page by Meta's Graph API (v27.0, read 2026-12-02), with a Page access token of the person's own app: such a token, made
/// from a long-lived user token, does not end. Posts (text, a link, a photo, scheduled), comments (read, answered, hidden, deleted) and
/// the Page itself.
/// </summary>
public static class FacebookPagesOperations
{
    public const string TemplateId = "facebook_pages";
    public const string PageField = "page_id";

    private const string PostFields = "id,message,created_time,permalink_url,status_type,full_picture,shares";
    private const string VideoHost = "https://graph-video.facebook.com";
    internal const string LeadFields = "id,created_time,field_data,form_id,ad_id,ad_name,campaign_name,is_organic,platform";
    private static readonly ConnectorField PostId = new("post_id", "The post: its ID (pageid_postid)", Place: ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField CommentId = new("comment_id", "The comment: its ID", Place: ConnectorFieldPlace.None) { Required = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "facebook_pages",
        DisplayName = "Facebook Pages",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://graph.facebook.com/v27.0",
        OtherBaseUrls = [VideoHost],
        BodyFormat = ConnectorBodyFormat.Form,
        SessionFields = [PageField],
        ConnectionTest = new ConnectorSessionTest("{page_id}?fields=id,name", answer => $"Connected to the Facebook Page {ConnectorJson.Text(answer?["name"]) ?? ConnectorJson.Text(answer?["id"])}."),
        Failure = reply => MetaGraph.Failure("Facebook", reply, "Make a Page token again, as the connection's guide says, and save it."),
        Resources =
        [
            new ConnectorResource("page", "Page", [new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads the Page: its name, category, description, followers and address.", ReadOnly = true, Run = async (call, ct) => MetaGraph.One(await call.Session.SendAsync(HttpMethod.Get, Page(call), new Dictionary<string, string> { ["fields"] = "id,name,category,about,description,followers_count,fan_count,link,website" }, null, retryAll: true, ct).ConfigureAwait(false)) }]),
            new ConnectorResource(
                "post",
                "Post",
                [
                    new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the Page's posts, newest first: their ID, text, date, address and picture.", ReadOnly = true, Run = (call, ct) => MetaGraph.PagesAsync(call.Session, $"{Page(call)}/posts", new Dictionary<string, string> { ["fields"] = PostFields }, MetaGraph.Limit(call), ct) },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a post: its text, date, address, picture, and its reactions and comments counted.", Fields = [PostId], ReadOnly = true, Run = async (call, ct) => MetaGraph.One(await call.Session.SendAsync(HttpMethod.Get, Id(call, "post_id"), new Dictionary<string, string> { ["fields"] = PostFields + ",reactions.summary(total_count).limit(0),comments.summary(total_count).limit(0)" }, null, retryAll: true, ct).ConfigureAwait(false)) },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Post",
                        Description = "Posts on the Page: text, with a link, a photo or several, now or scheduled (10 minutes to 30 days ahead).",
                        Fields =
                        [
                            new ConnectorField("message", "What it says", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Label = "Text" },
                            new ConnectorField("link", "A link shown with it", Place: ConnectorFieldPlace.None),
                            ConnectorFiles.Given with { Description = "A photo: a file of the workspace" },
                            new ConnectorField("image_url", "Or photos' public addresses, separated by commas: several make one post", Place: ConnectorFieldPlace.None) { Label = "Photo addresses" },
                            new ConnectorField("scheduled_at", "Posted later, at: 2026-12-10T09:00:00Z", Place: ConnectorFieldPlace.None) { Label = "Post at" },
                        ],
                        Run = CreateAsync,
                    },
                    new ConnectorOperation
                    {
                        Id = "update",
                        Label = "Update",
                        Description = "Changes the text of a post this app made.",
                        Fields = [PostId, new ConnectorField("message", "What it says", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Required = true, Label = "Text" }],
                        Run = async (call, ct) => MetaGraph.One(await call.Session.SendAsync(HttpMethod.Post, Id(call, "post_id"), null, new JsonObject { ["message"] = call.Inputs.Require("message") }, retryAll: false, ct).ConfigureAwait(false)),
                    },
                    new ConnectorOperation { Id = "delete", Label = "Delete", Description = "Deletes a post of the Page.", Fields = [PostId], Run = async (call, ct) => MetaGraph.One(await call.Session.SendAsync(HttpMethod.Delete, Id(call, "post_id"), null, null, retryAll: false, ct).ConfigureAwait(false)) },
                ]
            ),
            new ConnectorResource(
                "comment",
                "Comment",
                [
                    new ConnectorOperation { Id = "list", Label = "List", Description = "Lists a post's comments, newest first, hidden ones included: their ID, text, author, date and replies counted.", Fields = [PostId], ReadOnly = true, Run = (call, ct) => MetaGraph.PagesAsync(call.Session, $"{Id(call, "post_id")}/comments", new Dictionary<string, string> { ["fields"] = "id,message,from,created_time,is_hidden,comment_count,like_count", ["order"] = "reverse_chronological", ["filter"] = "stream" }, MetaGraph.Limit(call), ct) },
                    new ConnectorOperation
                    {
                        Id = "reply",
                        Label = "Reply",
                        Description = "Answers a comment, or comments on a post, as the Page.",
                        Fields = [new ConnectorField("comment_id", "The comment answered, or the post commented: its ID", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("message", "What it says", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Required = true, Label = "Text" }],
                        Run = async (call, ct) => MetaGraph.One(await call.Session.SendAsync(HttpMethod.Post, $"{Id(call, "comment_id")}/comments", null, new JsonObject { ["message"] = call.Inputs.Require("message") }, retryAll: false, ct).ConfigureAwait(false)),
                    },
                    new ConnectorOperation
                    {
                        Id = "hide",
                        Label = "Hide",
                        Description = "Hides a comment from everyone but its author and their friends, or shows it again.",
                        Fields = [CommentId, new ConnectorField("hidden", "Hidden (false shows it again)", ConnectorFieldKind.Boolean, ConnectorFieldPlace.None) { DefaultValue = true }],
                        Run = async (call, ct) => MetaGraph.One(await call.Session.SendAsync(HttpMethod.Post, Id(call, "comment_id"), null, new JsonObject { ["is_hidden"] = call.Inputs.Flag("hidden") != false }, retryAll: false, ct).ConfigureAwait(false)),
                    },
                    new ConnectorOperation { Id = "delete", Label = "Delete", Description = "Deletes a comment on the Page's posts.", Fields = [CommentId], Run = async (call, ct) => MetaGraph.One(await call.Session.SendAsync(HttpMethod.Delete, Id(call, "comment_id"), null, null, retryAll: false, ct).ConfigureAwait(false)) },
                ]
            ),
            new ConnectorResource(
                "video",
                "Video",
                [
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Post",
                        Description = "Posts a video on the Page, with its title and description, now or scheduled.",
                        Fields =
                        [
                            ConnectorFiles.Given with { Description = "The video: a file of the workspace (MP4)" },
                            new ConnectorField("video_url", "Or the video's public address", Place: ConnectorFieldPlace.None) { Label = "Video address" },
                            new ConnectorField("title", "Its title", Place: ConnectorFieldPlace.None),
                            new ConnectorField("description", "Its description", ConnectorFieldKind.LongText, ConnectorFieldPlace.None),
                            new ConnectorField("scheduled_at", "Posted later, at: 2026-12-10T09:00:00Z", Place: ConnectorFieldPlace.None) { Label = "Post at" },
                        ],
                        Run = VideoAsync,
                    },
                ]
            ),
            new ConnectorResource("lead_form", "Lead form", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the Page's lead ads forms: their ID, name, status and leads counted.", ReadOnly = true, Run = (call, ct) => MetaGraph.PagesAsync(call.Session, $"{Page(call)}/leadgen_forms", new Dictionary<string, string> { ["fields"] = "id,name,status,leads_count,created_time,locale" }, MetaGraph.Limit(call), ct) }]),
            new ConnectorResource(
                "lead",
                "Lead",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists a lead form's leads, newest first, or those since a moment: their ID, date, answers (by question), ad and campaign.",
                        Fields = [new ConnectorField("form_id", "The lead form: its ID", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("since", "Only those since: 2026-12-01T00:00:00Z", Place: ConnectorFieldPlace.None)],
                        ReadOnly = true,
                        Run = async (call, ct) =>
                        {
                            Dictionary<string, string> query = new() { ["fields"] = LeadFields };
                            if (call.Inputs.Text("since") is { } since)
                                query["filtering"] = new JsonArray(new JsonObject { ["field"] = "time_created", ["operator"] = "GREATER_THAN", ["value"] = Unix(since) }).ToJsonString();
                            ConnectorOutcome leads = await MetaGraph.PagesAsync(call.Session, $"{Id(call, "form_id")}/leads", query, MetaGraph.Limit(call), ct).ConfigureAwait(false);
                            foreach (JsonObject lead in (leads.Result as JsonArray ?? []).OfType<JsonObject>())
                                Answers(lead);
                            return leads;
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "get",
                        Label = "Read",
                        Description = "Reads a lead: its date, answers (by question), form, ad and campaign.",
                        Fields = [new ConnectorField("lead_id", "The lead: its ID", Place: ConnectorFieldPlace.None) { Required = true }],
                        ReadOnly = true,
                        Run = async (call, ct) => new ConnectorOutcome(Answers((await call.Session.SendAsync(HttpMethod.Get, Id(call, "lead_id"), new Dictionary<string, string> { ["fields"] = LeadFields }, null, retryAll: true, ct).ConfigureAwait(false))?.DeepClone() as JsonObject ?? []), 1),
                    },
                ]
            ),
            new ConnectorResource(
                "insights",
                "Insights",
                [
                    new ConnectorOperation
                    {
                        Id = "page",
                        Label = "Page",
                        Description = "Reads the Page's metrics by day, week or 28 days, as Meta names them: views, engagement, follows.",
                        Fields =
                        [
                            new ConnectorField("metrics", "Meta's metrics, separated by commas", Place: ConnectorFieldPlace.None) { Required = true, Placeholder = "page_media_view,page_post_engagements,page_follows" },
                            new ConnectorField("period", "By", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("day", "Day"), ("week", "Week"), ("days_28", "28 days")], DefaultValue = "day" },
                            new ConnectorField("since", "From: 2026-11-01", Place: ConnectorFieldPlace.None),
                            new ConnectorField("until", "To: 2026-11-30", Place: ConnectorFieldPlace.None),
                        ],
                        ReadOnly = true,
                        Run = async (call, ct) =>
                        {
                            Dictionary<string, string> query = new() { ["metric"] = Metrics(call), ["period"] = call.Inputs.Text("period") ?? "day" };
                            foreach (string name in new[] { "since", "until" })
                            {
                                if (call.Inputs.Text(name) is { } value)
                                    query[name] = value;
                            }

                            return MetaGraph.One((await call.Session.SendAsync(HttpMethod.Get, $"{Page(call)}/insights", query, null, retryAll: true, ct).ConfigureAwait(false))?["data"]);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "post",
                        Label = "Post",
                        Description = "Reads a post's metrics over its life, as Meta names them: views, reactions, clicks.",
                        Fields = [PostId, new ConnectorField("metrics", "Meta's metrics, separated by commas", Place: ConnectorFieldPlace.None) { Required = true, Placeholder = "post_media_view,post_reactions_by_type_total,post_clicks" }],
                        ReadOnly = true,
                        Run = async (call, ct) => MetaGraph.One((await call.Session.SendAsync(HttpMethod.Get, $"{Id(call, "post_id")}/insights", new Dictionary<string, string> { ["metric"] = Metrics(call) }, null, retryAll: true, ct).ConfigureAwait(false))?["data"]),
                    },
                ]
            ),
        ],
    };

    /// <summary>A lead's answers by question too (email: anna@acme.co), beside Meta's list of them.</summary>
    public static JsonObject Answers(JsonObject lead)
    {
        JsonObject answers = [];
        foreach (JsonNode? field in lead["field_data"] as JsonArray ?? [])
        {
            if (ConnectorJson.Text(field?["name"]) is { } name)
                answers[name] = string.Join(", ", (field?["values"] as JsonArray ?? []).Select(ConnectorJson.Text).Where(v => v is not null));
        }

        lead["answers"] = answers;
        return lead;
    }

    private static string Metrics(ConnectorCall call) => string.Join(',', call.Inputs.Require("metrics").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    private static long Unix(string at) =>
        DateTimeOffset.TryParse(at, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset parsed) ? parsed.ToUnixTimeSeconds() : throw new ConnectorException($"'{at}' is not a date: give it as in 2026-12-10T09:00:00Z.");

    private static MultipartFormDataContent Multipart(string name, GivenFile file, JsonObject fields)
    {
        MultipartFormDataContent form = [];
        ByteArrayContent bytes = new(file.Bytes);
        bytes.Headers.ContentType = new MediaTypeHeaderValue(file.MimeType);
        form.Add(bytes, name, file.Name);
        foreach ((string field, JsonNode? value) in fields)
            form.Add(new StringContent(ConnectorJson.Text(value) ?? string.Empty), field);
        return form;
    }

    private static async Task<ConnectorOutcome> CreateAsync(ConnectorCall call, CancellationToken ct)
    {
        string? message = call.Inputs.Text("message");
        long? scheduled = call.Inputs.Text("scheduled_at") is { } at ? Unix(at) : null;
        GivenFile? photo = await ConnectorFiles.GivenAsync(call, ct).ConfigureAwait(false);
        string[] urls = (call.Inputs.Text("image_url") ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        JsonObject post = [];
        if (scheduled is { } when)
        {
            post["published"] = false;
            post["scheduled_publish_time"] = when;
        }

        if (photo is null && urls.Length == 0)
        {
            if (message is null && call.Inputs.Text("link") is null)
                throw new ConnectorException("Give the post's text, a link or a photo.");
            if (message is not null)
                post["message"] = message;
            if (call.Inputs.Text("link") is { } link)
                post["link"] = link;
            return MetaGraph.One(await call.Session.SendAsync(HttpMethod.Post, $"{Page(call)}/feed", null, post, retryAll: false, ct).ConfigureAwait(false));
        }

        if (photo is not null && !photo.MimeType.StartsWith("image/", StringComparison.Ordinal))
            throw new ConnectorException($"'{photo.Name}' is not a photo.");

        // One photo: a photo post, its text the caption.
        if ((photo is not null && urls.Length == 0) || (photo is null && urls.Length == 1))
        {
            if (message is not null)
                post["caption"] = message;
            if (photo is null)
            {
                post["url"] = urls[0];
                return MetaGraph.One(await call.Session.SendAsync(HttpMethod.Post, $"{Page(call)}/photos", null, post, retryAll: false, ct).ConfigureAwait(false));
            }

            return MetaGraph.One(await call.Session.SendContentAsync(HttpMethod.Post, $"{Page(call)}/photos", null, () => Multipart("source", photo, post), retryAll: false, ct).ConfigureAwait(false));
        }

        // Several: each photo uploaded unpublished, then one post holds them all.
        List<string> ids = [];
        JsonObject held = new() { ["published"] = false };
        if (scheduled is not null)
            held["temporary"] = true;
        if (photo is not null)
            ids.Add(ConnectorJson.Text((await call.Session.SendContentAsync(HttpMethod.Post, $"{Page(call)}/photos", null, () => Multipart("source", photo, held), retryAll: false, ct).ConfigureAwait(false))?["id"]) ?? throw new ConnectorException("Facebook took the photo without giving its ID."));
        foreach (string url in urls)
        {
            JsonObject one = (JsonObject)held.DeepClone();
            one["url"] = url;
            ids.Add(ConnectorJson.Text((await call.Session.SendAsync(HttpMethod.Post, $"{Page(call)}/photos", null, one, retryAll: false, ct).ConfigureAwait(false))?["id"]) ?? throw new ConnectorException("Facebook took a photo without giving its ID."));
        }

        if (message is not null)
            post["message"] = message;
        for (int i = 0; i < ids.Count; i++)
            post[$"attached_media[{i}]"] = new JsonObject { ["media_fbid"] = ids[i] }.ToJsonString();
        if (scheduled is not null)
            post["unpublished_content_type"] = "SCHEDULED";
        return MetaGraph.One(await call.Session.SendAsync(HttpMethod.Post, $"{Page(call)}/feed", null, post, retryAll: false, ct).ConfigureAwait(false));
    }

    private static async Task<ConnectorOutcome> VideoAsync(ConnectorCall call, CancellationToken ct)
    {
        JsonObject video = [];
        foreach (string name in new[] { "title", "description" })
        {
            if (call.Inputs.Text(name) is { } value)
                video[name] = value;
        }

        if (call.Inputs.Text("scheduled_at") is { } at)
        {
            video["published"] = false;
            video["scheduled_publish_time"] = Unix(at);
        }

        // Videos go to Meta's own host for them.
        string path = $"{VideoHost}/v27.0/{Page(call)}/videos";
        GivenFile? file = await ConnectorFiles.GivenAsync(call, ct).ConfigureAwait(false);
        if (file is null)
        {
            video["file_url"] = call.Inputs.Text("video_url") ?? throw new ConnectorException("Give the video: a file of the workspace, or its public address.");
            return MetaGraph.One(await call.Session.SendAsync(HttpMethod.Post, path, null, video, retryAll: false, ct).ConfigureAwait(false));
        }

        if (!file.MimeType.StartsWith("video/", StringComparison.Ordinal))
            throw new ConnectorException($"'{file.Name}' is not a video.");
        return MetaGraph.One(await call.Session.SendContentAsync(HttpMethod.Post, path, null, () => Multipart("source", file, video), retryAll: false, ct).ConfigureAwait(false));
    }

    private static string Page(ConnectorCall call) => Uri.EscapeDataString(call.Session.FieldOrNull(PageField) ?? throw new ConnectorException("The Facebook connection has no Page ID."));

    private static string Id(ConnectorCall call, string field) => Uri.EscapeDataString(call.Inputs.Require(field));
}

/// <summary>
/// An Instagram professional account by Instagram's API with Instagram login (v27.0, read 2026-12-02), with a token the person's own app
/// gives in its dashboard: it lasts 60 days and is renewed each week while the connection is used. Posts (a photo, a reel, a story, a
/// carousel, from public addresses), comments (read, answered, hidden, deleted) and the account.
/// </summary>
public static class InstagramOperations
{
    public const string TemplateId = "instagram";

    private const string MediaFields = "id,caption,media_type,media_product_type,media_url,thumbnail_url,permalink,timestamp,like_count,comments_count";
    private const string AccountMetrics = "reach,views,accounts_engaged,total_interactions,likes,comments,shares,saves,profile_links_taps";
    private const string MediaMetrics = "views,reach,likes,comments,saved,shares,total_interactions";
    private static readonly ConnectorField MediaId = new("media_id", "The post: its ID", Place: ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField CommentId = new("comment_id", "The comment: its ID", Place: ConnectorFieldPlace.None) { Required = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "instagram",
        DisplayName = "Instagram",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://graph.instagram.com/v27.0",
        BodyFormat = ConnectorBodyFormat.Form,
        TokenRenewal = new ConnectorTokenRenewal(TimeSpan.FromDays(7), async (request, ct) =>
        {
            string root = request.BaseUrl[..request.BaseUrl.LastIndexOf('/')];
            return await RenewAsync(request.Http, $"{root}/refresh_access_token?grant_type=ig_refresh_token&access_token={Uri.EscapeDataString(request.Token)}", "Instagram", ct).ConfigureAwait(false);
        }),
        ConnectionTest = new ConnectorSessionTest("me?fields=user_id,username", answer => $"Connected to Instagram: @{ConnectorJson.Text(answer?["username"]) ?? "this account"}."),
        Failure = reply => MetaGraph.Failure("Instagram", reply, "Make a token again in your app's dashboard (Instagram, API setup with Instagram login) and save it."),
        Resources =
        [
            new ConnectorResource("account", "Account", [new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads the account: its username, name, biography, followers, follows and posts counted.", ReadOnly = true, Run = async (call, ct) => MetaGraph.One(await call.Session.SendAsync(HttpMethod.Get, "me", new Dictionary<string, string> { ["fields"] = "user_id,username,name,biography,website,followers_count,follows_count,media_count,profile_picture_url" }, null, retryAll: true, ct).ConfigureAwait(false)) }]),
            new ConnectorResource(
                "media",
                "Post",
                [
                    new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the account's posts, newest first: their ID, caption, kind, address, date, likes and comments counted.", ReadOnly = true, Run = async (call, ct) => await MetaGraph.PagesAsync(call.Session, $"{await AccountAsync(call.Session, ct).ConfigureAwait(false)}/media", new Dictionary<string, string> { ["fields"] = MediaFields }, MetaGraph.Limit(call), ct).ConfigureAwait(false) },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a post: its caption, kind, media, address, date, likes and comments counted.", Fields = [MediaId], ReadOnly = true, Run = async (call, ct) => MetaGraph.One(await call.Session.SendAsync(HttpMethod.Get, Uri.EscapeDataString(call.Inputs.Require("media_id")), new Dictionary<string, string> { ["fields"] = MediaFields }, null, retryAll: true, ct).ConfigureAwait(false)) },
                    new ConnectorOperation
                    {
                        Id = "publish",
                        Label = "Post",
                        Description = "Posts a photo, a reel, a story or a carousel (2 to 10 photos) with its caption, from public addresses (a JPEG photo, an MP4 video). 100 posts a day at most.",
                        Fields =
                        [
                            new ConnectorField("kind", "What it is", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Required = true, Choices = [("IMAGE", "A photo"), ("REELS", "A reel (a video)"), ("STORIES", "A story (a photo or a video)"), ("CAROUSEL", "A carousel of photos")], DefaultValue = "IMAGE" },
                            new ConnectorField("media_url", "The photo's or video's public address; a carousel's photos, separated by commas", Place: ConnectorFieldPlace.None) { Required = true, Label = "Media address" },
                            new ConnectorField("caption", "Its caption, with its #hashtags and @mentions", ConnectorFieldKind.LongText, ConnectorFieldPlace.None),
                        ],
                        Run = PublishAsync,
                    },
                ]
            ),
            new ConnectorResource(
                "comment",
                "Comment",
                [
                    new ConnectorOperation { Id = "list", Label = "List", Description = "Lists a post's comments: their ID, text, author, date, likes, whether hidden, and replies.", Fields = [MediaId], ReadOnly = true, Run = (call, ct) => MetaGraph.PagesAsync(call.Session, $"{Uri.EscapeDataString(call.Inputs.Require("media_id"))}/comments", new Dictionary<string, string> { ["fields"] = "id,text,username,timestamp,like_count,hidden,replies{id,text,username,timestamp}" }, MetaGraph.Limit(call), ct) },
                    new ConnectorOperation
                    {
                        Id = "reply",
                        Label = "Reply",
                        Description = "Answers a comment as the account.",
                        Fields = [CommentId, new ConnectorField("message", "What it says", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Required = true, Label = "Text" }],
                        Run = async (call, ct) => MetaGraph.One(await call.Session.SendAsync(HttpMethod.Post, $"{Uri.EscapeDataString(call.Inputs.Require("comment_id"))}/replies", null, new JsonObject { ["message"] = call.Inputs.Require("message") }, retryAll: false, ct).ConfigureAwait(false)),
                    },
                    new ConnectorOperation
                    {
                        Id = "hide",
                        Label = "Hide",
                        Description = "Hides a comment, or shows it again.",
                        Fields = [CommentId, new ConnectorField("hidden", "Hidden (false shows it again)", ConnectorFieldKind.Boolean, ConnectorFieldPlace.None) { DefaultValue = true }],
                        Run = async (call, ct) => MetaGraph.One(await call.Session.SendAsync(HttpMethod.Post, Uri.EscapeDataString(call.Inputs.Require("comment_id")), null, new JsonObject { ["hide"] = call.Inputs.Flag("hidden") != false }, retryAll: false, ct).ConfigureAwait(false)),
                    },
                    new ConnectorOperation { Id = "delete", Label = "Delete", Description = "Deletes a comment on the account's posts.", Fields = [CommentId], Run = async (call, ct) => MetaGraph.One(await call.Session.SendAsync(HttpMethod.Delete, Uri.EscapeDataString(call.Inputs.Require("comment_id")), null, null, retryAll: false, ct).ConfigureAwait(false)) },
                ]
            ),
            new ConnectorResource(
                "insights",
                "Insights",
                [
                    new ConnectorOperation
                    {
                        Id = "account",
                        Label = "Account",
                        Description = "Reads the account's totals between two days (the last day when none is given): reach, views, interactions, likes, comments, shares, saves, link taps.",
                        Fields =
                        [
                            new ConnectorField("metrics", "Instagram's metrics, separated by commas", Place: ConnectorFieldPlace.None) { Placeholder = AccountMetrics },
                            new ConnectorField("since", "From: 2026-11-01", Place: ConnectorFieldPlace.None),
                            new ConnectorField("until", "To: 2026-11-30", Place: ConnectorFieldPlace.None),
                        ],
                        ReadOnly = true,
                        Run = async (call, ct) =>
                        {
                            Dictionary<string, string> query = new() { ["metric"] = Metrics(call, AccountMetrics), ["period"] = "day", ["metric_type"] = "total_value" };
                            foreach (string name in new[] { "since", "until" })
                            {
                                if (call.Inputs.Text(name) is { } value)
                                    query[name] = value;
                            }

                            return MetaGraph.One((await call.Session.SendAsync(HttpMethod.Get, $"{await AccountAsync(call.Session, ct).ConfigureAwait(false)}/insights", query, null, retryAll: true, ct).ConfigureAwait(false))?["data"]);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "media",
                        Label = "Post",
                        Description = "Reads a post's metrics: views, reach, likes, comments, saves, shares, interactions.",
                        Fields = [MediaId, new ConnectorField("metrics", "Instagram's metrics, separated by commas", Place: ConnectorFieldPlace.None) { Placeholder = MediaMetrics }],
                        ReadOnly = true,
                        Run = async (call, ct) => MetaGraph.One((await call.Session.SendAsync(HttpMethod.Get, $"{Uri.EscapeDataString(call.Inputs.Require("media_id"))}/insights", new Dictionary<string, string> { ["metric"] = Metrics(call, MediaMetrics) }, null, retryAll: true, ct).ConfigureAwait(false))?["data"]),
                    },
                ]
            ),
        ],
    };

    private static string Metrics(ConnectorCall call, string otherwise) =>
        call.Inputs.Text("metrics") is { } given ? string.Join(',', given.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) : otherwise;

    /// <summary>The pause between two looks at a container being made: five seconds, shorter in tests.</summary>
    public static TimeSpan? Pause { get; set; }

    private static async Task<ConnectorOutcome> PublishAsync(ConnectorCall call, CancellationToken ct)
    {
        string account = await AccountAsync(call.Session, ct).ConfigureAwait(false);
        string kind = call.Inputs.Text("kind") ?? "IMAGE";
        string[] urls = call.Inputs.Require("media_url").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string? caption = call.Inputs.Text("caption");
        bool Video(string url) => url.Split('?')[0].EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) || url.Split('?')[0].EndsWith(".mov", StringComparison.OrdinalIgnoreCase);

        string container;
        if (kind == "CAROUSEL")
        {
            if (urls.Length is < 2 or > 10)
                throw new ConnectorException("A carousel holds 2 to 10 photos: give their addresses, separated by commas.");
            List<string> children = [];
            foreach (string url in urls)
            {
                JsonObject child = new() { ["is_carousel_item"] = true };
                if (Video(url))
                {
                    child["media_type"] = "VIDEO";
                    child["video_url"] = url;
                }
                else
                {
                    child["image_url"] = url;
                }

                string id = await ContainerAsync(call.Session, account, child, ct).ConfigureAwait(false);
                await MetaGraph.WaitReadyAsync(call.Session, id, "status_code", Pause, ct).ConfigureAwait(false);
                children.Add(id);
            }

            JsonObject parent = new() { ["media_type"] = "CAROUSEL", ["children"] = string.Join(',', children) };
            if (caption is not null)
                parent["caption"] = caption;
            container = await ContainerAsync(call.Session, account, parent, ct).ConfigureAwait(false);
        }
        else
        {
            JsonObject media = [];
            string url = urls.Length == 1 ? urls[0] : throw new ConnectorException("Give one address: several are for a carousel.");
            if (kind == "REELS" || (kind == "STORIES" && Video(url)))
            {
                media["media_type"] = kind;
                media["video_url"] = url;
            }
            else
            {
                if (kind == "STORIES")
                    media["media_type"] = "STORIES";
                media["image_url"] = url;
            }

            if (caption is not null && kind != "STORIES")
                media["caption"] = caption;
            container = await ContainerAsync(call.Session, account, media, ct).ConfigureAwait(false);
        }

        await MetaGraph.WaitReadyAsync(call.Session, container, "status_code", Pause, ct).ConfigureAwait(false);
        JsonNode? published = await call.Session.SendAsync(HttpMethod.Post, $"{account}/media_publish", null, new JsonObject { ["creation_id"] = container }, retryAll: false, ct).ConfigureAwait(false);
        string mediaId = ConnectorJson.Text(published?["id"]) ?? throw new ConnectorException("Instagram published without giving the post's ID.");
        return MetaGraph.One(await call.Session.SendAsync(HttpMethod.Get, Uri.EscapeDataString(mediaId), new Dictionary<string, string> { ["fields"] = "id,permalink,media_type,timestamp" }, null, retryAll: true, ct).ConfigureAwait(false) ?? new JsonObject { ["id"] = mediaId });
    }

    private static async Task<string> ContainerAsync(ConnectorSession session, string account, JsonObject media, CancellationToken ct) =>
        ConnectorJson.Text((await session.SendAsync(HttpMethod.Post, $"{account}/media", null, media, retryAll: false, ct).ConfigureAwait(false))?["id"]) ?? throw new ConnectorException("Instagram made no container for the post.");

    private static async Task<string> AccountAsync(ConnectorSession session, CancellationToken ct) =>
        Uri.EscapeDataString(ConnectorJson.Text((await session.SendAsync(HttpMethod.Get, "me", new Dictionary<string, string> { ["fields"] = "user_id" }, null, retryAll: true, ct).ConfigureAwait(false))?["user_id"]) ?? throw new ConnectorException("Instagram gave the account without its ID."));

    /// <summary>A token renewed by its own address (Instagram's, Threads'): the new token, or why not.</summary>
    public static async Task<string> RenewAsync(HttpClient http, string address, string service, CancellationToken ct)
    {
        using HttpResponseMessage response = await http.GetAsync(address, ct).ConfigureAwait(false);
        JsonNode? answer = ConnectorJson.TryParse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        return response.IsSuccessStatusCode && ConnectorJson.Text(answer?["access_token"]) is { Length: > 0 } token
            ? token
            : throw new ConnectorException($"{service} did not renew the token: {ConnectorJson.Text(answer?["error"]?["message"]) ?? ConnectorJson.Text(answer?["error_message"]) ?? $"HTTP {(int)response.StatusCode}"}.", (int)response.StatusCode);
    }
}

/// <summary>
/// A Threads account by Meta's Threads API (v1.0, read 2026-12-02), with a token of the person's own app, they being its Threads
/// tester: it lasts 60 days and is renewed each week while the connection is used; a token of an hour is first made one of 60 days
/// with the app's secret. Posts (text, a photo, a video, a link, a reply), replies (read, hidden), insights, deletes.
/// </summary>
public static class ThreadsOperations
{
    public const string TemplateId = "threads";
    public const string SecretField = "app_secret";

    private const string PostFields = "id,text,media_type,media_url,permalink,timestamp,shortcode,is_quote_post,topic_tag";
    private static readonly ConnectorField PostId = new("post_id", "The post: its ID", Place: ConnectorFieldPlace.None) { Required = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "threads",
        DisplayName = "Threads",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://graph.threads.com/v1.0",
        BodyFormat = ConnectorBodyFormat.Form,
        SessionFields = [SecretField],
        TokenRenewal = new ConnectorTokenRenewal(TimeSpan.FromDays(7), async (request, ct) =>
        {
            string root = request.BaseUrl[..request.BaseUrl.LastIndexOf('/')];
            string token = Uri.EscapeDataString(request.Token);
            try
            {
                return await InstagramOperations.RenewAsync(request.Http, $"{root}/refresh_access_token?grant_type=th_refresh_token&access_token={token}", "Threads", ct).ConfigureAwait(false);
            }
            catch (ConnectorException) when (request.Fields.TryGetValue(SecretField, out string? secret))
            {
                // A token of an hour, as the token generator gives: made one of 60 days with the app's secret.
                return await InstagramOperations.RenewAsync(request.Http, $"{root}/access_token?grant_type=th_exchange_token&client_secret={Uri.EscapeDataString(secret)}&access_token={token}", "Threads", ct).ConfigureAwait(false);
            }
        }),
        ConnectionTest = new ConnectorSessionTest("me?fields=id,username", answer => $"Connected to Threads: @{ConnectorJson.Text(answer?["username"]) ?? "this account"}."),
        Failure = reply => MetaGraph.Failure("Threads", reply, "Make a token again (your app, Threads use case) and save it."),
        Resources =
        [
            new ConnectorResource("account", "Account", [new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads the account: its ID, username, name and biography.", ReadOnly = true, Run = async (call, ct) => MetaGraph.One(await call.Session.SendAsync(HttpMethod.Get, "me", new Dictionary<string, string> { ["fields"] = "id,username,name,threads_biography,threads_profile_picture_url" }, null, retryAll: true, ct).ConfigureAwait(false)) }]),
            new ConnectorResource(
                "post",
                "Post",
                [
                    new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the account's posts, newest first: their ID, text, kind, address and date.", ReadOnly = true, Run = (call, ct) => MetaGraph.PagesAsync(call.Session, "me/threads", new Dictionary<string, string> { ["fields"] = PostFields }, MetaGraph.Limit(call), ct) },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a post: its text, kind, media, address and date.", Fields = [PostId], ReadOnly = true, Run = async (call, ct) => MetaGraph.One(await call.Session.SendAsync(HttpMethod.Get, Uri.EscapeDataString(call.Inputs.Require("post_id")), new Dictionary<string, string> { ["fields"] = PostFields }, null, retryAll: true, ct).ConfigureAwait(false)) },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Post",
                        Description = "Posts on Threads (500 characters at most): text, a photo or a video from a public address, a link, a topic, or a reply; who may answer is chosen. 250 posts a day at most.",
                        Fields =
                        [
                            new ConnectorField("text", "What it says", ConnectorFieldKind.LongText, ConnectorFieldPlace.None),
                            new ConnectorField("media_url", "A photo's (JPEG, PNG) or video's (MP4, MOV) public address", Place: ConnectorFieldPlace.None) { Label = "Media address" },
                            new ConnectorField("link", "A link shown with a text post", Place: ConnectorFieldPlace.None),
                            new ConnectorField("reply_to", "In reply to this post: its ID", Place: ConnectorFieldPlace.None),
                            new ConnectorField("topic", "Its topic, without #", Place: ConnectorFieldPlace.None),
                            new ConnectorField("reply_control", "Who may answer", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("everyone", "Everyone"), ("accounts_you_follow", "Accounts it follows"), ("mentioned_only", "Those it mentions"), ("followers_only", "Its followers")] },
                        ],
                        Run = CreateAsync,
                    },
                    new ConnectorOperation { Id = "insights", Label = "Insights", Description = "Reads a post's views, likes, replies, reposts, quotes and shares.", Fields = [PostId], ReadOnly = true, Run = async (call, ct) => MetaGraph.One(await call.Session.SendAsync(HttpMethod.Get, $"{Uri.EscapeDataString(call.Inputs.Require("post_id"))}/insights", new Dictionary<string, string> { ["metric"] = "views,likes,replies,reposts,quotes,shares" }, null, retryAll: true, ct).ConfigureAwait(false)) },
                    new ConnectorOperation { Id = "delete", Label = "Delete", Description = "Deletes a post of the account (100 a day at most; the token needs threads_delete).", Fields = [PostId], Run = async (call, ct) => MetaGraph.One(await call.Session.SendAsync(HttpMethod.Delete, Uri.EscapeDataString(call.Inputs.Require("post_id")), null, null, retryAll: false, ct).ConfigureAwait(false)) },
                ]
            ),
            new ConnectorResource(
                "reply",
                "Reply",
                [
                    new ConnectorOperation { Id = "list", Label = "List", Description = "Lists a post's replies: their ID, text, author, date and whether hidden.", Fields = [PostId], ReadOnly = true, Run = (call, ct) => MetaGraph.PagesAsync(call.Session, $"{Uri.EscapeDataString(call.Inputs.Require("post_id"))}/replies", new Dictionary<string, string> { ["fields"] = "id,text,username,permalink,timestamp,hide_status" }, MetaGraph.Limit(call), ct) },
                    new ConnectorOperation
                    {
                        Id = "hide",
                        Label = "Hide",
                        Description = "Hides a reply to one of the account's posts, or shows it again.",
                        Fields = [new ConnectorField("reply_id", "The reply: its ID", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("hidden", "Hidden (false shows it again)", ConnectorFieldKind.Boolean, ConnectorFieldPlace.None) { DefaultValue = true }],
                        Run = async (call, ct) => MetaGraph.One(await call.Session.SendAsync(HttpMethod.Post, $"{Uri.EscapeDataString(call.Inputs.Require("reply_id"))}/manage_reply", null, new JsonObject { ["hide"] = call.Inputs.Flag("hidden") != false }, retryAll: false, ct).ConfigureAwait(false)),
                    },
                ]
            ),
        ],
    };

    private static async Task<ConnectorOutcome> CreateAsync(ConnectorCall call, CancellationToken ct)
    {
        string? text = call.Inputs.Text("text");
        string? media = call.Inputs.Text("media_url");
        if (text is null && media is null)
            throw new ConnectorException("Give the post's text, or a photo or video.");
        if (text is not null && new StringInfo(text).LengthInTextElements > 500)
            throw new ConnectorException("A Threads post holds 500 characters at most.");
        JsonObject post = [];
        if (media is null)
        {
            post["media_type"] = "TEXT";
            if (call.Inputs.Text("link") is { } link)
                post["link_attachment"] = link;
        }
        else
        {
            bool video = media.Split('?')[0].EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) || media.Split('?')[0].EndsWith(".mov", StringComparison.OrdinalIgnoreCase);
            post["media_type"] = video ? "VIDEO" : "IMAGE";
            post[video ? "video_url" : "image_url"] = media;
        }

        if (text is not null)
            post["text"] = text;
        foreach ((string field, string parameter) in new[] { ("reply_to", "reply_to_id"), ("topic", "topic_tag"), ("reply_control", "reply_control") })
        {
            if (call.Inputs.Text(field) is { } value)
                post[parameter] = value;
        }

        string container = ConnectorJson.Text((await call.Session.SendAsync(HttpMethod.Post, "me/threads", null, post, retryAll: false, ct).ConfigureAwait(false))?["id"]) ?? throw new ConnectorException("Threads made no container for the post.");
        if (media is not null)
            await MetaGraph.WaitReadyAsync(call.Session, container, "status", InstagramOperations.Pause, ct).ConfigureAwait(false);
        JsonNode? published = await call.Session.SendAsync(HttpMethod.Post, "me/threads_publish", null, new JsonObject { ["creation_id"] = container }, retryAll: false, ct).ConfigureAwait(false);
        string id = ConnectorJson.Text(published?["id"]) ?? throw new ConnectorException("Threads published without giving the post's ID.");
        return MetaGraph.One(await call.Session.SendAsync(HttpMethod.Get, Uri.EscapeDataString(id), new Dictionary<string, string> { ["fields"] = "id,permalink,timestamp" }, null, retryAll: true, ct).ConfigureAwait(false) ?? new JsonObject { ["id"] = id });
    }
}

/// <summary>A Facebook Page's API, shared by its step and its agent tool.</summary>
public sealed class FacebookPagesService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(FacebookPagesOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

/// <summary>Instagram's API, shared by its step and its agent tool.</summary>
public sealed class InstagramService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(InstagramOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

/// <summary>Threads' API, shared by its step and its agent tool.</summary>
public sealed class ThreadsService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(ThreadsOperations.Definition, credentialsService, httpClientFactory, logger, configuration);
