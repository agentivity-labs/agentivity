using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>
/// YouTube's Data API v3 (read 2026-12-02), with an API key of the person's own Google Cloud project: public data only, no Google
/// sign-in and so no app to have verified. Channels, their videos, videos, search, comments and playlists. A day gives 10,000 units
/// (a call is one) and 100 searches. Its trigger is a channel's new video, pushed by Google's WebSub hub.
/// </summary>
public static class YouTubeOperations
{
    public const string TemplateId = "youtube";

    private static readonly ConnectorPagination Pages = new("items", "nextPageToken", "pageToken", "maxResults", 50);
    private static readonly ConnectorField Channel = new("channel", "The channel: its ID (UC…) or handle (@acme)", Place: ConnectorFieldPlace.None) { Required = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "youtube",
        DisplayName = "YouTube",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://www.googleapis.com/youtube/v3",
        Auth = ConnectorAuth.InQuery(new Dictionary<string, string> { ["key"] = "token" }),
        ConnectionTest = new ConnectorSessionTest("i18nRegions?part=snippet&hl=en", _ => "Connected to YouTube: the API key works."),
        Failure = Failure,
        Resources =
        [
            new ConnectorResource(
                "channel",
                "Channel",
                [
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a channel: its title, description, subscribers, views and videos counted, and its uploads playlist.", Fields = [Channel], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await ChannelAsync(call.Session, call.Inputs.Require("channel"), ct).ConfigureAwait(false)).DeepClone(), 1) },
                    new ConnectorOperation
                    {
                        Id = "videos",
                        Label = "Videos",
                        Description = "Lists a channel's videos, newest first: their ID, title, description and date.",
                        Fields = [Channel],
                        ReadOnly = true,
                        Run = async (call, ct) =>
                        {
                            JsonObject channel = await ChannelAsync(call.Session, call.Inputs.Require("channel"), ct).ConfigureAwait(false);
                            string uploads = ConnectorJson.Text(channel["contentDetails"]?["relatedPlaylists"]?["uploads"]) ?? throw new ConnectorException("YouTube gave the channel without its uploads.");
                            return await call.Session.PaginateAsync(HttpMethod.Get, "playlistItems", new Dictionary<string, string> { ["part"] = "snippet,contentDetails", ["playlistId"] = uploads }, null, Pages, Limit(call), retryAll: true, ct).ConfigureAwait(false);
                        },
                    },
                ]
            ),
            new ConnectorResource(
                "video",
                "Video",
                [
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads videos (up to 50): their title, description, tags, duration, views, likes and comments counted.", Path = "videos?part=snippet,contentDetails,statistics", Fields = [new ConnectorField("id", "The videos: their IDs, separated by commas", Place: ConnectorFieldPlace.Query) { Required = true, Label = "Videos" }], ResultPath = "items" },
                    new ConnectorOperation
                    {
                        Id = "search",
                        Label = "Search",
                        Description = "Finds videos by words, on all of YouTube or one channel, by relevance, date or views. YouTube allows 100 searches a day.",
                        Path = "search?part=snippet&type=video",
                        Fields =
                        [
                            new ConnectorField("q", "The words", Place: ConnectorFieldPlace.Query) { Label = "Search" },
                            new ConnectorField("channelId", "Only this channel's: its ID (UC…)", Place: ConnectorFieldPlace.Query) { Label = "Channel ID" },
                            new ConnectorField("order", "Order", ConnectorFieldKind.Choice, ConnectorFieldPlace.Query) { Choices = [("relevance", "Relevance"), ("date", "Newest first"), ("viewCount", "Most viewed first"), ("rating", "Best rated first")] },
                            new ConnectorField("publishedAfter", "Published after: 2026-12-01T00:00:00Z", Place: ConnectorFieldPlace.Query) { Label = "Published after" },
                        ],
                        Pagination = Pages,
                    },
                ]
            ),
            new ConnectorResource(
                "comment",
                "Comment",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists a video's comments with their first replies, newest or most relevant first, or those with words.",
                        Path = "commentThreads?part=snippet,replies",
                        Fields = [new ConnectorField("videoId", "The video: its ID", Place: ConnectorFieldPlace.Query) { Required = true, Label = "Video ID" }, new ConnectorField("order", "Order", ConnectorFieldKind.Choice, ConnectorFieldPlace.Query) { Choices = [("time", "Newest first"), ("relevance", "Most relevant first")] }, new ConnectorField("searchTerms", "Only those with these words", Place: ConnectorFieldPlace.Query) { Label = "Words" }],
                        Pagination = Pages with { PageSize = 100 },
                    },
                ]
            ),
            new ConnectorResource(
                "playlist",
                "Playlist",
                [
                    new ConnectorOperation { Id = "list", Label = "List", Description = "Lists a channel's playlists: their ID, title, description and videos counted.", Path = "playlists?part=snippet,contentDetails", Fields = [new ConnectorField("channelId", "The channel: its ID (UC…)", Place: ConnectorFieldPlace.Query) { Required = true, Label = "Channel ID" }], Pagination = Pages },
                    new ConnectorOperation { Id = "items", Label = "Videos", Description = "Lists a playlist's videos, in its order.", Path = "playlistItems?part=snippet,contentDetails", Fields = [new ConnectorField("playlistId", "The playlist: its ID (PL…)", Place: ConnectorFieldPlace.Query) { Required = true, Label = "Playlist ID" }], Pagination = Pages },
                ]
            ),
        ],
    };

    private static int Limit(ConnectorCall call) => call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1);

    /// <summary>A channel, by its ID (UC…) or its handle (@acme): one call either way.</summary>
    public static async Task<JsonObject> ChannelAsync(ConnectorSession session, string channel, CancellationToken ct)
    {
        string given = channel.Trim();
        if (given.Contains("youtube.com/", StringComparison.OrdinalIgnoreCase))
            given = given[(given.LastIndexOf('/') + 1)..];
        Dictionary<string, string> query = new() { ["part"] = "snippet,statistics,contentDetails" };
        if (given.StartsWith("UC", StringComparison.Ordinal) && given.Length == 24)
            query["id"] = given;
        else
            query["forHandle"] = given.StartsWith('@') ? given : "@" + given;
        JsonNode? answer = await session.SendAsync(HttpMethod.Get, "channels", query, null, retryAll: true, ct).ConfigureAwait(false);
        return (answer?["items"] as JsonArray)?.FirstOrDefault() as JsonObject ?? throw new ConnectorException($"YouTube has no channel '{channel}': give its ID (UC…) or its handle (@acme).");
    }

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["error"]?["message"]);
        string? reason = ConnectorJson.Text((reply.Json?["error"]?["errors"] as JsonArray)?.FirstOrDefault()?["reason"]);
        return reason switch
        {
            "quotaExceeded" => "YouTube's quota for this API key is spent for today (10,000 units, 100 searches): it comes back at midnight, Pacific time.",
            "keyInvalid" or "keyExpired" => "YouTube refused the API key. Copy it again from the Google Cloud console (APIs and services, Credentials).",
            "accessNotConfigured" => "YouTube Data API v3 is not turned on in this key's Google Cloud project: turn it on (APIs and services, Library).",
            "commentsDisabled" => "This video's comments are turned off.",
            _ => said is null ? ConnectorJson.StatusMessage("YouTube", reply) : $"YouTube: {said}",
        };
    }
}

/// <summary>
/// Ghost's Admin API (read 2026-12-02), on the site's own address, with a custom integration's Admin API key (id:secret): a token of
/// five minutes is signed with it for each few calls. Posts (written in HTML, published, scheduled, sent as a newsletter), members,
/// newsletters and images. Its triggers are webhooks made by API, whose address carries the engine's secret.
/// </summary>
public static class GhostOperations
{
    public const string TemplateId = "ghost";

    private static readonly ConnectorPagination Pages = new("posts", string.Empty, "page", "limit", 100) { PageNumber = true };
    private static readonly ConnectorField PostId = new("post_id", "The post: its ID", Place: ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField Status = new("status", "Its state", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("draft", "Draft"), ("published", "Published"), ("scheduled", "Scheduled (at its publication date)")] };

    // Declared before the definition, which reads it.
    private static readonly ConnectorField[] PostFields =
    [
        new ConnectorField("tags", "Its tags, separated by commas (new ones are made)", Place: ConnectorFieldPlace.None),
        new ConnectorField("custom_excerpt", "Its excerpt", Place: ConnectorFieldPlace.None) { Label = "Excerpt" },
        new ConnectorField("feature_image", "Its picture: an address", Place: ConnectorFieldPlace.None) { Label = "Picture" },
        ConnectorFiles.Given with { Description = "Or its picture: a file of the workspace, uploaded" },
        new ConnectorField("published_at", "Its publication date: 2026-12-10T09:00:00Z (a scheduled post's is in the future)", Place: ConnectorFieldPlace.None) { Label = "Publication date" },
        new ConnectorField("visibility", "Who reads it", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("public", "Everyone"), ("members", "Members"), ("paid", "Paid members")] },
        new ConnectorField("newsletter", "Also email it with this newsletter, once published: its slug", Place: ConnectorFieldPlace.None),
        new ConnectorField("email_segment", "To these members: all, status:free or status:-free (paid)", Place: ConnectorFieldPlace.None) { Label = "Email to" },
    ];

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "ghost",
        DisplayName = "Ghost",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://localhost",
        Site = ConnectorSite.OwnHost("site", "/ghost/api/admin"),
        TokenField = "jwt",
        TokenIssuer = new ConnectorTokenIssuer(["admin_api_key"], (request, _) => Task.FromResult(Token(request.Fields.TryGetValue("admin_api_key", out string? key) ? key : null, DateTimeOffset.UtcNow))),
        Auth = ConnectorAuth.InHeader("Authorization", "Ghost "),
        Headers = new Dictionary<string, string> { ["Accept-Version"] = "v5.0" },
        ConnectionTest = new ConnectorSessionTest("posts/?limit=1&fields=id", _ => "Connected to Ghost: the Admin API key may read the posts."),
        Failure = Failure,
        Resources =
        [
            new ConnectorResource(
                "post",
                "Post",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the posts, newest first, or those in a state or with a tag: their ID, title, address, state, dates, tags and text.",
                        Fields = [Status with { Description = "Only those in this state" }, new ConnectorField("tag", "Only those with this tag: its slug", Place: ConnectorFieldPlace.None)],
                        ReadOnly = true,
                        Run = (call, ct) =>
                        {
                            List<string> filter = [];
                            if (call.Inputs.Text("status") is { } status)
                                filter.Add($"status:{Nql(status)}");
                            if (call.Inputs.Text("tag") is { } tag)
                                filter.Add($"tag:{Nql(tag)}");
                            Dictionary<string, string> query = new() { ["formats"] = "plaintext", ["include"] = "tags,authors", ["order"] = "updated_at desc" };
                            if (filter.Count > 0)
                                query["filter"] = string.Join('+', filter);
                            return call.Session.PaginateAsync(HttpMethod.Get, "posts/", query, null, Pages, call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1), retryAll: true, ct);
                        },
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a post: its title, HTML, state, dates, tags, authors and excerpt.", Fields = [PostId], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome(await PostAsync(call.Session, call.Inputs.Require("post_id"), ct).ConfigureAwait(false), 1) },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Writes a post in HTML, as a draft, published now or scheduled, with its tags, excerpt and picture; published with a newsletter, it is also emailed to its members.",
                        Fields =
                        [
                            new ConnectorField("title", "Its title", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("html", "Its text, in HTML", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Label = "HTML" },
                            Status with { DefaultValue = "draft" },
                            .. PostFields,
                        ],
                        Run = (call, ct) => SaveAsync(call, null, ct),
                    },
                    new ConnectorOperation
                    {
                        Id = "update",
                        Label = "Update",
                        Description = "Changes a post: its title, text, state (published, back to draft), tags, excerpt or picture; published with a newsletter, it is also emailed to its members.",
                        Fields =
                        [
                            PostId,
                            new ConnectorField("title", "Its title", Place: ConnectorFieldPlace.None),
                            new ConnectorField("html", "Its text, in HTML", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Label = "HTML" },
                            Status,
                            .. PostFields,
                        ],
                        Run = (call, ct) => SaveAsync(call, call.Inputs.Require("post_id"), ct),
                    },
                    new ConnectorOperation
                    {
                        Id = "delete",
                        Label = "Delete",
                        Description = "Deletes a post.",
                        Fields = [PostId],
                        Run = async (call, ct) =>
                        {
                            await call.Session.SendAsync(HttpMethod.Delete, $"posts/{Uri.EscapeDataString(call.Inputs.Require("post_id"))}/", null, null, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(new JsonObject { ["deleted"] = call.Inputs.Require("post_id") }, 1);
                        },
                    },
                ]
            ),
            new ConnectorResource(
                "member",
                "Member",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "Find",
                        Description = "Finds members by email address or label, or lists the newest: their ID, name, email, status (free, paid), labels and newsletters.",
                        Fields = [new ConnectorField("email", "Their email address", Place: ConnectorFieldPlace.None), new ConnectorField("label", "Only those with this label: its slug", Place: ConnectorFieldPlace.None)],
                        ReadOnly = true,
                        Run = (call, ct) =>
                        {
                            List<string> filter = [];
                            if (call.Inputs.Text("email") is { } email)
                                filter.Add($"email:{Nql(email)}");
                            if (call.Inputs.Text("label") is { } label)
                                filter.Add($"label:{Nql(label)}");
                            Dictionary<string, string> query = new() { ["include"] = "labels,newsletters" };
                            if (filter.Count > 0)
                                query["filter"] = string.Join('+', filter);
                            return call.Session.PaginateAsync(HttpMethod.Get, "members/", query, null, Pages with { ItemsPath = "members" }, call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1), retryAll: true, ct);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Adds a member (subscribed to the site's default newsletters), with labels and a note.",
                        Fields = [new ConnectorField("email", "Their email address", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("name", "Their name", Place: ConnectorFieldPlace.None), new ConnectorField("labels", "Their labels, separated by commas", Place: ConnectorFieldPlace.None), new ConnectorField("note", "A note on them, for the team", Place: ConnectorFieldPlace.None)],
                        Run = (call, ct) => SaveMemberAsync(call, null, ct),
                    },
                    new ConnectorOperation
                    {
                        Id = "update",
                        Label = "Update",
                        Description = "Changes a member's name, labels (replaced) or note.",
                        Fields = [new ConnectorField("member_id", "The member: their ID", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("name", "Their name", Place: ConnectorFieldPlace.None), new ConnectorField("labels", "Their labels, separated by commas", Place: ConnectorFieldPlace.None), new ConnectorField("note", "A note on them, for the team", Place: ConnectorFieldPlace.None)],
                        Run = (call, ct) => SaveMemberAsync(call, call.Inputs.Require("member_id"), ct),
                    },
                ]
            ),
            new ConnectorResource("newsletter", "Newsletter", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the newsletters: their ID, name, slug (to send a post with) and status.", Path = "newsletters/?limit=50", ResultPath = "newsletters" }]),
            new ConnectorResource(
                "image",
                "Image",
                [
                    new ConnectorOperation
                    {
                        Id = "upload",
                        Label = "Upload",
                        Description = "Uploads an image to the site: its address, for a post's picture or its HTML.",
                        Fields = [ConnectorFiles.Given with { Description = "The image: a file of the workspace" }],
                        Run = async (call, ct) =>
                        {
                            GivenFile image = await ConnectorFiles.GivenAsync(call, ct).ConfigureAwait(false) ?? throw new ConnectorException("Give the image: a file of the workspace.");
                            return new ConnectorOutcome(new JsonObject { ["url"] = await UploadAsync(call.Session, image, ct).ConfigureAwait(false) }, 1);
                        },
                    },
                ]
            ),
        ],
    };


    private static async Task<ConnectorOutcome> SaveAsync(ConnectorCall call, string? postId, CancellationToken ct)
    {
        JsonObject post = [];
        foreach (string name in new[] { "title", "html", "status", "custom_excerpt", "feature_image", "published_at", "visibility" })
        {
            if (call.Inputs.Text(name) is { } value)
                post[name] = value;
        }

        if (call.Inputs.Text("tags") is { } tags)
            post["tags"] = new JsonArray([.. tags.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(t => (JsonNode)t)]);
        if (await ConnectorFiles.GivenAsync(call, ct).ConfigureAwait(false) is { } picture)
            post["feature_image"] = await UploadAsync(call.Session, picture, ct).ConfigureAwait(false);

        Dictionary<string, string> query = new() { ["source"] = "html" };
        if (call.Inputs.Text("newsletter") is { } newsletter)
        {
            query["newsletter"] = newsletter;
            if (call.Inputs.Text("email_segment") is { } segment)
                query["email_segment"] = segment;
        }

        JsonNode? saved;
        if (postId is null)
        {
            saved = await call.Session.SendAsync(HttpMethod.Post, "posts/", query, new JsonObject { ["posts"] = new JsonArray(post) }, retryAll: false, ct).ConfigureAwait(false);
        }
        else
        {
            // Ghost takes a change only with the post's last updated_at: two writers do not overwrite each other.
            post["updated_at"] = ConnectorJson.Text((await PostAsync(call.Session, postId, ct).ConfigureAwait(false))["updated_at"]);
            saved = await call.Session.SendAsync(HttpMethod.Put, $"posts/{Uri.EscapeDataString(postId)}/", query, new JsonObject { ["posts"] = new JsonArray(post) }, retryAll: false, ct).ConfigureAwait(false);
        }

        return new ConnectorOutcome((saved?["posts"] as JsonArray)?.FirstOrDefault()?.DeepClone(), 1);
    }

    private static async Task<ConnectorOutcome> SaveMemberAsync(ConnectorCall call, string? memberId, CancellationToken ct)
    {
        JsonObject member = [];
        foreach (string name in new[] { "email", "name", "note" })
        {
            if (call.Inputs.Text(name) is { } value)
                member[name] = value;
        }

        if (call.Inputs.Text("labels") is { } labels)
            member["labels"] = new JsonArray([.. labels.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(l => (JsonNode)new JsonObject { ["name"] = l })]);
        JsonObject body = new() { ["members"] = new JsonArray(member) };
        JsonNode? saved = memberId is null
            ? await call.Session.SendAsync(HttpMethod.Post, "members/", null, body, retryAll: false, ct).ConfigureAwait(false)
            : await call.Session.SendAsync(HttpMethod.Put, $"members/{Uri.EscapeDataString(memberId)}/", null, body, retryAll: false, ct).ConfigureAwait(false);
        return new ConnectorOutcome((saved?["members"] as JsonArray)?.FirstOrDefault()?.DeepClone(), 1);
    }

    private static async Task<JsonObject> PostAsync(ConnectorSession session, string postId, CancellationToken ct)
    {
        JsonNode? answer = await session.SendAsync(HttpMethod.Get, $"posts/{Uri.EscapeDataString(postId)}/", new Dictionary<string, string> { ["formats"] = "html", ["include"] = "tags,authors" }, null, retryAll: true, ct).ConfigureAwait(false);
        return (answer?["posts"] as JsonArray)?.FirstOrDefault()?.DeepClone() as JsonObject ?? throw new ConnectorException("Ghost has no such post.");
    }

    private static async Task<string> UploadAsync(ConnectorSession session, GivenFile image, CancellationToken ct)
    {
        if (!image.MimeType.StartsWith("image/", StringComparison.Ordinal))
            throw new ConnectorException($"'{image.Name}' is not an image.");
        JsonNode? uploaded = await session.SendContentAsync(HttpMethod.Post, "images/upload/", null, () =>
        {
            MultipartFormDataContent form = [];
            ByteArrayContent bytes = new(image.Bytes);
            bytes.Headers.ContentType = new MediaTypeHeaderValue(image.MimeType);
            form.Add(bytes, "file", image.Name);
            return form;
        }, retryAll: false, ct).ConfigureAwait(false);
        return ConnectorJson.Text((uploaded?["images"] as JsonArray)?.FirstOrDefault()?["url"]) ?? throw new ConnectorException("Ghost took the image without giving its address.");
    }

    /// <summary>A value in Ghost's filters (NQL), quoted.</summary>
    private static string Nql(string value) => $"'{value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "\\'", StringComparison.Ordinal)}'";

    /// <summary>The token an Admin API key (id:secret, the secret in hex) signs: HS256, for /admin/, five minutes.</summary>
    public static ConnectorIssuedToken Token(string? key, DateTimeOffset now)
    {
        string[] parts = (key ?? string.Empty).Trim().Split(':');
        byte[] secret;
        try
        {
            secret = parts.Length == 2 && parts[0].Length > 0 ? Convert.FromHexString(parts[1]) : throw new FormatException();
        }
        catch (FormatException)
        {
            throw new ConnectorException("This is not a Ghost Admin API key: copy it whole (id:secret) from Ghost's Settings, Integrations, your custom integration.");
        }

        static string Part(JsonObject json) => Convert.ToBase64String(Encoding.UTF8.GetBytes(json.ToJsonString())).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        long issued = now.ToUnixTimeSeconds();
        string signed = $"{Part(new JsonObject { ["alg"] = "HS256", ["typ"] = "JWT", ["kid"] = parts[0] })}.{Part(new JsonObject { ["iat"] = issued, ["exp"] = issued + 300, ["aud"] = "/admin/" })}";
        string signature = Convert.ToBase64String(HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes(signed))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        // Kept a minute less than it lasts: never sent when about to end.
        return new ConnectorIssuedToken($"{signed}.{signature}", now.AddMinutes(4));
    }

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        JsonNode? error = (reply.Json?["errors"] as JsonArray)?.FirstOrDefault();
        string? said = ConnectorJson.Text(error?["message"]);
        string? context = ConnectorJson.Text(error?["context"]);
        return reply.Status switch
        {
            401 => "Ghost refused the Admin API key. Copy it again from Settings, Integrations, your custom integration, and check the site's address.",
            403 => "Ghost says this integration may not do this.",
            _ => said is null ? ConnectorJson.StatusMessage("Ghost", reply) : $"Ghost: {said}{(context is null ? "" : $" ({context})")}",
        };
    }
}

/// <summary>YouTube's API, shared by its step and its agent tool.</summary>
public sealed class YouTubeService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(YouTubeOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

/// <summary>Ghost's Admin API, shared by its step and its agent tool.</summary>
public sealed class GhostService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(GhostOperations.Definition, credentialsService, httpClientFactory, logger, configuration);
