using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>
/// Bluesky's AT Protocol (read 2026-12-02), on the account's server (bsky.social when none is named), with its handle and an app
/// password: a session token for each two hours or so. Posts (with their links, hashtags and mentions made clickable, an image,
/// a reply), likes, reposts, follows, feeds, search, profiles and notifications. No trigger: Bluesky calls no address.
/// </summary>
public static partial class BlueskyOperations
{
    public const string TemplateId = "bluesky";

    private const int MostImageBytes = 1_000_000;

    private static readonly ConnectorField PostUri = new("post_uri", "The post: its at:// address", Place: ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField Actor = new("actor", "The account: its handle (anna.bsky.social) or DID; this account when empty", Place: ConnectorFieldPlace.None);

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "bluesky",
        DisplayName = "Bluesky",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://bsky.social/xrpc",
        Site = ConnectorSite.OwnHost("service", "/xrpc", defaultHost: "bsky.social"),
        TokenField = "access_jwt",
        TokenIssuer = new ConnectorTokenIssuer(["identifier", "app_password"], IssueAsync),
        ConnectionTest = new ConnectorSessionTest("com.atproto.server.getSession", answer => $"Connected to Bluesky: @{ConnectorJson.Text(answer?["handle"]) ?? "this account"}."),
        Failure = Failure,
        Resources =
        [
            new ConnectorResource(
                "post",
                "Post",
                [
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Post",
                        Description = "Posts on Bluesky (300 characters at most), its links, #hashtags and @mentions made clickable, with an image or as a reply.",
                        Fields =
                        [
                            new ConnectorField("text", "What it says", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Required = true },
                            ConnectorFiles.Given with { Description = "An image: a file of the workspace (1 MB at most)" },
                            new ConnectorField("alt", "The image described, for those who cannot see it", Place: ConnectorFieldPlace.None) { Label = "Image description" },
                            new ConnectorField("reply_to", "In reply to this post: its at:// address", Place: ConnectorFieldPlace.None),
                            new ConnectorField("language", "Its language: en, fr", Place: ConnectorFieldPlace.None),
                        ],
                        Run = CreatePostAsync,
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a post with its replies: its text, author, counts and thread.", Fields = [PostUri], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, "app.bsky.feed.getPostThread", new Dictionary<string, string> { ["uri"] = call.Inputs.Require("post_uri") }, null, retryAll: true, ct).ConfigureAwait(false))?["thread"]?.DeepClone(), 1) },
                    new ConnectorOperation
                    {
                        Id = "delete",
                        Label = "Delete",
                        Description = "Deletes a post of this account.",
                        Fields = [PostUri],
                        Run = async (call, ct) =>
                        {
                            (string repo, string collection, string key) = Parts(call.Inputs.Require("post_uri"));
                            await call.Session.SendAsync(HttpMethod.Post, "com.atproto.repo.deleteRecord", null, new JsonObject { ["repo"] = repo, ["collection"] = collection, ["rkey"] = key }, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(new JsonObject { ["deleted"] = call.Inputs.Require("post_uri") }, 1);
                        },
                    },
                    new ConnectorOperation { Id = "like", Label = "Like", Description = "Likes a post.", Fields = [PostUri], Run = (call, ct) => ReactAsync(call, "app.bsky.feed.like", ct) },
                    new ConnectorOperation { Id = "repost", Label = "Repost", Description = "Reposts a post to this account's followers.", Fields = [PostUri], Run = (call, ct) => ReactAsync(call, "app.bsky.feed.repost", ct) },
                    new ConnectorOperation
                    {
                        Id = "search",
                        Label = "Search",
                        Description = "Finds posts with words, a #hashtag, or from:handle, newest or most liked first.",
                        Fields = [new ConnectorField("query", "The words: agents, #ai, from:anna.bsky.social", Place: ConnectorFieldPlace.None) { Required = true, Label = "Search" }, new ConnectorField("sort", "Order", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("latest", "Newest first"), ("top", "Most liked first")], DefaultValue = "latest" }],
                        ReadOnly = true,
                        Run = (call, ct) => call.Session.PaginateAsync(HttpMethod.Get, "app.bsky.feed.searchPosts", new Dictionary<string, string> { ["q"] = call.Inputs.Require("query"), ["sort"] = call.Inputs.Text("sort") ?? "latest" }, null, Pages("posts"), Limit(call), retryAll: true, ct),
                    },
                ]
            ),
            new ConnectorResource(
                "feed",
                "Feed",
                [
                    new ConnectorOperation
                    {
                        Id = "author",
                        Label = "Posts of an account",
                        Description = "Lists an account's posts and reposts, newest first: their text, address, counts and date.",
                        Fields = [Actor],
                        ReadOnly = true,
                        Run = async (call, ct) => await call.Session.PaginateAsync(HttpMethod.Get, "app.bsky.feed.getAuthorFeed", new Dictionary<string, string> { ["actor"] = call.Inputs.Text("actor") ?? (await MeAsync(call.Session, ct).ConfigureAwait(false)).Did }, null, Pages("feed"), Limit(call), retryAll: true, ct).ConfigureAwait(false),
                    },
                    new ConnectorOperation { Id = "timeline", Label = "Timeline", Description = "Lists the posts of the accounts this one follows, newest first.", ReadOnly = true, Run = (call, ct) => call.Session.PaginateAsync(HttpMethod.Get, "app.bsky.feed.getTimeline", [], null, Pages("feed"), Limit(call), retryAll: true, ct) },
                ]
            ),
            new ConnectorResource(
                "account",
                "Account",
                [
                    new ConnectorOperation
                    {
                        Id = "get",
                        Label = "Read profile",
                        Description = "Reads an account's profile: its name, description, followers, follows and posts counted.",
                        Fields = [Actor],
                        ReadOnly = true,
                        Run = async (call, ct) => new ConnectorOutcome((await ProfileAsync(call.Session, call.Inputs.Text("actor") ?? (await MeAsync(call.Session, ct).ConfigureAwait(false)).Did, ct).ConfigureAwait(false)).DeepClone(), 1),
                    },
                    new ConnectorOperation
                    {
                        Id = "follow",
                        Label = "Follow",
                        Description = "Follows an account.",
                        Fields = [Actor with { Required = true, Description = "The account: its handle (anna.bsky.social) or DID" }],
                        Run = async (call, ct) =>
                        {
                            string did = ConnectorJson.Text((await ProfileAsync(call.Session, call.Inputs.Require("actor"), ct).ConfigureAwait(false))["did"]) ?? throw new ConnectorException("Bluesky gave the account without its DID.");
                            return new ConnectorOutcome(await RecordAsync(call.Session, "app.bsky.graph.follow", new JsonObject { ["subject"] = did, ["createdAt"] = Now() }, ct).ConfigureAwait(false), 1);
                        },
                    },
                    new ConnectorOperation { Id = "notifications", Label = "Notifications", Description = "Lists this account's notifications, newest first: likes, reposts, follows, mentions, replies and quotes.", ReadOnly = true, Run = (call, ct) => call.Session.PaginateAsync(HttpMethod.Get, "app.bsky.notification.listNotifications", [], null, Pages("notifications"), Limit(call), retryAll: true, ct) },
                ]
            ),
        ],
    };

    private static ConnectorPagination Pages(string items) => new(items, "cursor", "cursor", "limit", 100);

    private static int Limit(ConnectorCall call) => call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1);

    private static async Task<ConnectorOutcome> CreatePostAsync(ConnectorCall call, CancellationToken ct)
    {
        string text = call.Inputs.Require("text");
        int length = new StringInfo(text).LengthInTextElements;
        if (length > 300)
            throw new ConnectorException($"A Bluesky post holds 300 characters at most: this one has {length}.");
        JsonObject record = new() { ["$type"] = "app.bsky.feed.post", ["text"] = text, ["createdAt"] = Now() };
        JsonArray facets = await FacetsAsync(call.Session, text, ct).ConfigureAwait(false);
        if (facets.Count > 0)
            record["facets"] = facets;
        if (call.Inputs.Text("language") is { } language)
            record["langs"] = new JsonArray(language);
        if (call.Inputs.Text("reply_to") is { } replyTo)
        {
            JsonObject parent = await PostAsync(call.Session, replyTo, ct).ConfigureAwait(false);
            JsonObject parentRef = new() { ["uri"] = ConnectorJson.Text(parent["uri"]), ["cid"] = ConnectorJson.Text(parent["cid"]) };
            JsonNode root = parent["record"]?["reply"]?["root"]?.DeepClone() ?? parentRef.DeepClone();
            record["reply"] = new JsonObject { ["root"] = root, ["parent"] = parentRef };
        }

        if (await ConnectorFiles.GivenAsync(call, ct).ConfigureAwait(false) is { } image)
        {
            if (!image.MimeType.StartsWith("image/", StringComparison.Ordinal))
                throw new ConnectorException($"'{image.Name}' is not an image: Bluesky takes JPEG, PNG, WebP or GIF.");
            if (image.Bytes.Length > MostImageBytes)
                throw new ConnectorException($"'{image.Name}' is larger than 1 MB, the most Bluesky takes for an image.");
            JsonNode? uploaded = await call.Session.SendContentAsync(HttpMethod.Post, "com.atproto.repo.uploadBlob", null, () => Bytes(image.Bytes, image.MimeType), retryAll: false, ct).ConfigureAwait(false);
            record["embed"] = new JsonObject
            {
                ["$type"] = "app.bsky.embed.images",
                ["images"] = new JsonArray(new JsonObject { ["alt"] = call.Inputs.Text("alt") ?? string.Empty, ["image"] = uploaded?["blob"]?.DeepClone() }),
            };
        }

        JsonObject made = await RecordAsync(call.Session, "app.bsky.feed.post", record, ct).ConfigureAwait(false);
        if (ConnectorJson.Text(made["uri"]) is { } uri)
            made["url"] = WebAddress(uri, (await MeAsync(call.Session, ct).ConfigureAwait(false)).Handle);
        return new ConnectorOutcome(made, 1);
    }

    /// <summary>A post's page on bsky.app, from its at:// address.</summary>
    public static string WebAddress(string uri, string handle) => $"https://bsky.app/profile/{handle}/post/{Parts(uri).Key}";

    private static async Task<ConnectorOutcome> ReactAsync(ConnectorCall call, string collection, CancellationToken ct)
    {
        JsonObject post = await PostAsync(call.Session, call.Inputs.Require("post_uri"), ct).ConfigureAwait(false);
        JsonObject subject = new() { ["uri"] = ConnectorJson.Text(post["uri"]), ["cid"] = ConnectorJson.Text(post["cid"]) };
        return new ConnectorOutcome(await RecordAsync(call.Session, collection, new JsonObject { ["subject"] = subject, ["createdAt"] = Now() }, ct).ConfigureAwait(false), 1);
    }

    private static async Task<JsonObject> RecordAsync(ConnectorSession session, string collection, JsonObject record, CancellationToken ct)
    {
        record["$type"] = collection;
        JsonObject body = new() { ["repo"] = (await MeAsync(session, ct).ConfigureAwait(false)).Did, ["collection"] = collection, ["record"] = record };
        return (await session.SendAsync(HttpMethod.Post, "com.atproto.repo.createRecord", null, body, retryAll: false, ct).ConfigureAwait(false))?.DeepClone() as JsonObject ?? [];
    }

    private static async Task<JsonObject> PostAsync(ConnectorSession session, string uri, CancellationToken ct)
    {
        if (!uri.StartsWith("at://", StringComparison.Ordinal))
            throw new ConnectorException($"'{uri}' is not a Bluesky post's address: give its at:// address, as a post's result says it.");
        JsonNode? answer = await session.SendAsync(HttpMethod.Get, "app.bsky.feed.getPosts", new Dictionary<string, string> { ["uris"] = uri }, null, retryAll: true, ct).ConfigureAwait(false);
        return (answer?["posts"] as JsonArray)?.FirstOrDefault() as JsonObject ?? throw new ConnectorException("Bluesky has no such post: it was deleted, or the address is wrong.");
    }

    private static async Task<JsonObject> ProfileAsync(ConnectorSession session, string actor, CancellationToken ct) =>
        await session.SendAsync(HttpMethod.Get, "app.bsky.actor.getProfile", new Dictionary<string, string> { ["actor"] = actor.TrimStart('@') }, null, retryAll: true, ct).ConfigureAwait(false) as JsonObject ?? [];

    private static async Task<(string Did, string Handle)> MeAsync(ConnectorSession session, CancellationToken ct)
    {
        JsonNode? me = await session.SendAsync(HttpMethod.Get, "com.atproto.server.getSession", null, null, retryAll: true, ct).ConfigureAwait(false);
        return (ConnectorJson.Text(me?["did"]) ?? throw new ConnectorException("Bluesky gave the session without its DID."), ConnectorJson.Text(me?["handle"]) ?? ConnectorJson.Text(me?["did"])!);
    }

    /// <summary>
    /// The links, #hashtags and @mentions of a text, as Bluesky marks them to be clickable: their places counted in UTF-8 bytes. A
    /// mention whose handle Bluesky does not know stays plain text.
    /// </summary>
    public static async Task<JsonArray> FacetsAsync(ConnectorSession? session, string text, CancellationToken ct)
    {
        JsonArray facets = [];
        static JsonObject Index(string text, int start, int length) => new() { ["byteStart"] = Encoding.UTF8.GetByteCount(text.AsSpan(0, start)), ["byteEnd"] = Encoding.UTF8.GetByteCount(text.AsSpan(0, start + length)) };
        foreach (Match link in Link().Matches(text))
        {
            string url = link.Value.TrimEnd('.', ',', ';', ':', '!', '?', ')', '"', '\'');
            facets.Add(new JsonObject { ["index"] = Index(text, link.Index, url.Length), ["features"] = new JsonArray(new JsonObject { ["$type"] = "app.bsky.richtext.facet#link", ["uri"] = url }) });
        }

        foreach (Match tag in Hashtag().Matches(text))
        {
            Group name = tag.Groups[1];
            facets.Add(new JsonObject { ["index"] = Index(text, name.Index - 1, name.Length + 1), ["features"] = new JsonArray(new JsonObject { ["$type"] = "app.bsky.richtext.facet#tag", ["tag"] = name.Value }) });
        }

        foreach (Match mention in Mention().Matches(text))
        {
            Group handle = mention.Groups[1];
            if (session is null)
                continue;
            string? did;
            try
            {
                did = ConnectorJson.Text((await session.SendAsync(HttpMethod.Get, "com.atproto.identity.resolveHandle", new Dictionary<string, string> { ["handle"] = handle.Value }, null, retryAll: true, ct).ConfigureAwait(false))?["did"]);
            }
            catch (ConnectorException)
            {
                did = null;
            }

            if (did is not null)
                facets.Add(new JsonObject { ["index"] = Index(text, handle.Index - 1, handle.Length + 1), ["features"] = new JsonArray(new JsonObject { ["$type"] = "app.bsky.richtext.facet#mention", ["did"] = did }) });
        }

        return facets;
    }

    /// <summary>at://did/collection/key, in its parts.</summary>
    private static (string Repo, string Collection, string Key) Parts(string uri)
    {
        string[] parts = uri.StartsWith("at://", StringComparison.Ordinal) ? uri[5..].Split('/') : [];
        return parts.Length == 3 ? (parts[0], parts[1], parts[2]) : throw new ConnectorException($"'{uri}' is not a Bluesky post's address: give its at:// address.");
    }

    private static string Now() => DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    private static ByteArrayContent Bytes(byte[] bytes, string type)
    {
        ByteArrayContent content = new(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue(type);
        return content;
    }

    private static async Task<ConnectorIssuedToken> IssueAsync(ConnectorTokenRequest request, CancellationToken ct)
    {
        string identifier = request.Fields.TryGetValue("identifier", out string? given) ? given.TrimStart('@') : throw new ConnectorException("The Bluesky connection needs the account's handle.");
        string password = request.Fields.TryGetValue("app_password", out string? secret) ? secret : throw new ConnectorException("The Bluesky connection needs an app password.");
        using HttpResponseMessage response = await request.Http.PostAsync($"{request.BaseUrl}/com.atproto.server.createSession", new StringContent(new JsonObject { ["identifier"] = identifier, ["password"] = password }.ToJsonString(), Encoding.UTF8, "application/json"), ct).ConfigureAwait(false);
        JsonNode? answer = ConnectorJson.TryParse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        if (!response.IsSuccessStatusCode || ConnectorJson.Text(answer?["accessJwt"]) is not { } token)
        {
            string? said = ConnectorJson.Text(answer?["message"]);
            throw new ConnectorException((int)response.StatusCode == 401
                ? "Bluesky refused the handle and app password. Make an app password again (Settings, Privacy and security, App passwords) and check the handle."
                : $"Bluesky did not open a session{(said is null ? "" : $": {said}")}.", (int)response.StatusCode);
        }

        return new ConnectorIssuedToken(token, ExpiresAt(token) ?? DateTimeOffset.UtcNow.AddMinutes(30));
    }

    // The token says when it ends (exp, in its payload).
    private static DateTimeOffset? ExpiresAt(string jwt)
    {
        string[] parts = jwt.Split('.');
        if (parts.Length < 2)
            return null;
        try
        {
            string payload = parts[1].Replace('-', '+').Replace('_', '/');
            payload = payload.PadRight(payload.Length + ((4 - payload.Length % 4) % 4), '=');
            return JsonNode.Parse(Convert.FromBase64String(payload))?["exp"] is JsonValue exp && exp.TryGetValue(out long seconds) ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;
        }
        catch (Exception ex) when (ex is FormatException or System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["message"]);
        return (reply.Status, ConnectorJson.Text(reply.Json?["error"])) switch
        {
            (_, "ExpiredToken") or (401, _) => "Bluesky refused the session. Check the handle and the app password on the connection.",
            (429, _) => "Bluesky is receiving too many calls from this account. Try again later.",
            _ => said is null ? ConnectorJson.StatusMessage("Bluesky", reply) : $"Bluesky: {said}",
        };
    }

    [GeneratedRegex(@"https?://[^\s<>""]+")]
    private static partial Regex Link();

    [GeneratedRegex(@"(?<![\p{L}\p{N}_/])#([\p{L}\p{N}_]*\p{L}[\p{L}\p{N}_]*)")]
    private static partial Regex Hashtag();

    [GeneratedRegex(@"(?<![\p{L}\p{N}_/])@((?:[a-zA-Z0-9](?:[a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?\.)+[a-zA-Z]{2,})")]
    private static partial Regex Mention();
}

/// <summary>
/// Mastodon's API (read 2026-12-02), on the account's own server (mastodon.social when none is named), with an access token made in
/// its Development settings: statuses (posted with images, a content warning, a visibility, as a reply, or scheduled; read, deleted,
/// favourited, boosted), timelines, notifications, search and follows. No trigger: a server's webhooks are for its admins only.
/// </summary>
public static class MastodonOperations
{
    public const string TemplateId = "mastodon";

    private static readonly ConnectorField StatusId = new("status_id", "The post: its ID", Place: ConnectorFieldPlace.Path) { Required = true };
    private static readonly ConnectorPagination Pages = new(string.Empty, string.Empty, "max_id", "limit", 40) { CursorFromLastItem = "id" };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "mastodon",
        DisplayName = "Mastodon",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://mastodon.social/api",
        Site = ConnectorSite.OwnHost("instance", "/api", defaultHost: "mastodon.social"),
        ConnectionTest = new ConnectorSessionTest("v1/accounts/verify_credentials", answer => $"Connected to Mastodon: @{ConnectorJson.Text(answer?["acct"]) ?? "this account"}."),
        Failure = Failure,
        Resources =
        [
            new ConnectorResource(
                "status",
                "Post",
                [
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Post",
                        Description = "Posts on Mastodon: public, unlisted, followers only or a direct message, with an image, a content warning, as a reply, or at a later time.",
                        Fields =
                        [
                            new ConnectorField("status", "What it says", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Required = true, Label = "Text" },
                            ConnectorFiles.Given with { Description = "An image or a video: a file of the workspace" },
                            new ConnectorField("alt", "The image described, for those who cannot see it", Place: ConnectorFieldPlace.None) { Label = "Image description" },
                            new ConnectorField("visibility", "Who sees it", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("public", "Everyone"), ("unlisted", "Everyone, out of the public timelines"), ("private", "Followers only"), ("direct", "Those it mentions only")], DefaultValue = "public" },
                            new ConnectorField("spoiler_text", "A content warning shown before it", Place: ConnectorFieldPlace.None) { Label = "Content warning" },
                            new ConnectorField("in_reply_to_id", "In reply to this post: its ID", Place: ConnectorFieldPlace.None) { Label = "Reply to" },
                            new ConnectorField("language", "Its language: en, fr", Place: ConnectorFieldPlace.None),
                            new ConnectorField("scheduled_at", "Posted later, at: 2026-12-10T09:00:00Z (5 minutes from now at least)", Place: ConnectorFieldPlace.None) { Label = "Post at" },
                        ],
                        Run = CreateAsync,
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a post: its text, author, media, counts and date.", Path = "v1/statuses/{status_id}", Fields = [StatusId] },
                    new ConnectorOperation { Id = "context", Label = "Replies", Description = "Reads the posts before a post (what it replies to) and after it (its replies).", Path = "v1/statuses/{status_id}/context", Fields = [StatusId] },
                    new ConnectorOperation { Id = "delete", Label = "Delete", Description = "Deletes a post of this account.", Method = HttpMethod.Delete, Path = "v1/statuses/{status_id}", Fields = [StatusId] },
                    new ConnectorOperation { Id = "favourite", Label = "Favourite", Description = "Favourites a post.", Method = HttpMethod.Post, Path = "v1/statuses/{status_id}/favourite", Fields = [StatusId] },
                    new ConnectorOperation { Id = "boost", Label = "Boost", Description = "Boosts a post to this account's followers.", Method = HttpMethod.Post, Path = "v1/statuses/{status_id}/reblog", Fields = [StatusId] },
                ]
            ),
            new ConnectorResource(
                "timeline",
                "Timeline",
                [
                    new ConnectorOperation { Id = "home", Label = "Home", Description = "Lists the posts of the accounts this one follows, newest first.", Path = "v1/timelines/home", Pagination = Pages },
                    new ConnectorOperation
                    {
                        Id = "mine",
                        Label = "This account's posts",
                        Description = "Lists this account's own posts, newest first.",
                        Fields = [new ConnectorField("exclude_replies", "Without its replies", ConnectorFieldKind.Boolean, ConnectorFieldPlace.None)],
                        ReadOnly = true,
                        Run = async (call, ct) =>
                        {
                            string id = ConnectorJson.Text((await call.Session.SendAsync(HttpMethod.Get, "v1/accounts/verify_credentials", null, null, retryAll: true, ct).ConfigureAwait(false))?["id"]) ?? throw new ConnectorException("Mastodon gave the account without its ID.");
                            Dictionary<string, string> query = [];
                            if (call.Inputs.Flag("exclude_replies") == true)
                                query["exclude_replies"] = "true";
                            return await call.Session.PaginateAsync(HttpMethod.Get, $"v1/accounts/{Uri.EscapeDataString(id)}/statuses", query, null, Pages, call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1), retryAll: true, ct).ConfigureAwait(false);
                        },
                    },
                    new ConnectorOperation { Id = "hashtag", Label = "Hashtag", Description = "Lists the public posts with a hashtag, newest first.", Path = "v1/timelines/tag/{hashtag}", Fields = [new ConnectorField("hashtag", "The hashtag, without #", Place: ConnectorFieldPlace.Path) { Required = true }], Pagination = Pages },
                ]
            ),
            new ConnectorResource(
                "notification",
                "Notification",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists this account's notifications, newest first: mentions, replies, favourites, boosts and follows.",
                        Path = "v1/notifications",
                        Fields = [new ConnectorField("types[]", "Only these", ConnectorFieldKind.Choice, ConnectorFieldPlace.Query) { Label = "Kind", Choices = [("mention", "Mentions and replies"), ("favourite", "Favourites"), ("reblog", "Boosts"), ("follow", "Follows")] }],
                        Pagination = Pages,
                    },
                ]
            ),
            new ConnectorResource(
                "search",
                "Search",
                [
                    new ConnectorOperation
                    {
                        Id = "run",
                        Label = "Search",
                        Description = "Finds accounts, hashtags and posts (posts only where the server allows full-text search).",
                        Path = "v2/search",
                        Fields = [new ConnectorField("q", "The words, an @account or a #hashtag", Place: ConnectorFieldPlace.Query) { Required = true, Label = "Search" }, new ConnectorField("type", "Only these", ConnectorFieldKind.Choice, ConnectorFieldPlace.Query) { Choices = [("accounts", "Accounts"), ("hashtags", "Hashtags"), ("statuses", "Posts")] }, new ConnectorField("resolve", "Also look on other servers", ConnectorFieldKind.Boolean, ConnectorFieldPlace.Query)],
                    },
                ]
            ),
            new ConnectorResource(
                "account",
                "Account",
                [
                    new ConnectorOperation { Id = "me", Label = "This account", Description = "Reads this account: its name, note, followers, follows and posts counted.", Path = "v1/accounts/verify_credentials" },
                    new ConnectorOperation
                    {
                        Id = "follow",
                        Label = "Follow",
                        Description = "Follows an account, of this server or another.",
                        Fields = [new ConnectorField("acct", "The account: anna or anna@other.server", Place: ConnectorFieldPlace.None) { Required = true, Label = "Account" }],
                        Run = async (call, ct) =>
                        {
                            string id = ConnectorJson.Text((await call.Session.SendAsync(HttpMethod.Get, "v1/accounts/lookup", new Dictionary<string, string> { ["acct"] = call.Inputs.Require("acct").TrimStart('@') }, null, retryAll: true, ct).ConfigureAwait(false))?["id"]) ?? throw new ConnectorException("Mastodon has no such account.");
                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, $"v1/accounts/{Uri.EscapeDataString(id)}/follow", null, new JsonObject(), retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1);
                        },
                    },
                ]
            ),
        ],
    };

    private static async Task<ConnectorOutcome> CreateAsync(ConnectorCall call, CancellationToken ct)
    {
        JsonObject status = new() { ["status"] = call.Inputs.Require("status") };
        foreach (string name in new[] { "visibility", "spoiler_text", "in_reply_to_id", "language", "scheduled_at" })
        {
            if (call.Inputs.Text(name) is { } value)
                status[name] = value;
        }

        if (await ConnectorFiles.GivenAsync(call, ct).ConfigureAwait(false) is { } file)
            status["media_ids"] = new JsonArray(await MediaAsync(call, file, ct).ConfigureAwait(false));

        // The same key twice posts once: a try sent again does not post twice.
        Dictionary<string, string> once = new() { ["Idempotency-Key"] = Guid.NewGuid().ToString("N") };
        return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, "v1/statuses", null, status, once, retryAll: true, ct).ConfigureAwait(false))?.DeepClone(), 1);
    }

    // Uploaded, then waited for while the server makes it ready: a post cannot hold media still being processed.
    private static async Task<string> MediaAsync(ConnectorCall call, GivenFile file, CancellationToken ct)
    {
        string? alt = call.Inputs.Text("alt");
        JsonNode? media = await call.Session.SendContentAsync(HttpMethod.Post, "v2/media", null, () =>
        {
            MultipartFormDataContent form = [];
            ByteArrayContent bytes = new(file.Bytes);
            bytes.Headers.ContentType = new MediaTypeHeaderValue(file.MimeType);
            form.Add(bytes, "file", file.Name);
            if (alt is not null)
                form.Add(new StringContent(alt), "description");
            return form;
        }, retryAll: false, ct).ConfigureAwait(false);
        string id = ConnectorJson.Text(media?["id"]) ?? throw new ConnectorException("Mastodon took the file without giving its ID.");
        for (int wait = 0; media?["url"] is null && wait < 20; wait++)
        {
            await Task.Delay(TimeSpan.FromSeconds(1), ct).ConfigureAwait(false);
            media = await call.Session.SendAsync(HttpMethod.Get, $"v1/media/{Uri.EscapeDataString(id)}", null, null, retryAll: true, ct).ConfigureAwait(false);
        }

        return media?["url"] is null ? throw new ConnectorException("Mastodon is still processing the file: try again in a moment.") : id;
    }

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["error"]);
        return reply.Status switch
        {
            401 => "Mastodon refused the access token. Make one again in Preferences, Development, and check the server.",
            403 => "This Mastodon token may not do this: give its application the scope (read, write, follow) in Preferences, Development.",
            429 => "Mastodon is receiving too many calls from this account (300 in 5 minutes). Try again in a few minutes.",
            _ => said is null ? ConnectorJson.StatusMessage("Mastodon", reply) : $"Mastodon: {said}",
        };
    }
}

/// <summary>
/// LinkedIn's API (read 2026-12-02), for a member's own profile, with an access token of the member's own developer app (the products
/// Share on LinkedIn and Sign In with LinkedIn using OpenID Connect: openid, profile, w_member_social), made in LinkedIn's token
/// generator: it lasts 60 days. Posts (text, a link, an image), comments and deletes. Reading a member's posts is for LinkedIn's
/// partners only, and so are its webhooks: no trigger.
/// </summary>
public static partial class LinkedInOperations
{
    public const string TemplateId = "linkedin";
    public const string Version = "202611";

    private static readonly ConnectorField PostUrn = new("post_urn", "The post: its URN (urn:li:share:… or urn:li:ugcPost:…)", Place: ConnectorFieldPlace.None) { Required = true, Label = "Post" };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "linkedin",
        DisplayName = "LinkedIn",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.linkedin.com",
        OtherBaseUrls = ["https://www.linkedin.com/dms-uploads", "https://api.linkedin.com/mediaUpload"],
        Headers = new Dictionary<string, string> { ["LinkedIn-Version"] = Version, ["X-Restli-Protocol-Version"] = "2.0.0" },
        ConnectionTest = new ConnectorSessionTest("v2/userinfo", answer => $"Connected to LinkedIn: {ConnectorJson.Text(answer?["name"]) ?? "this member"}."),
        Failure = Failure,
        Resources =
        [
            new ConnectorResource("profile", "Profile", [new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads the member's name, picture and ID.", Path = "v2/userinfo" }]),
            new ConnectorResource(
                "post",
                "Post",
                [
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Post",
                        Description = "Posts on the member's profile: text, with a link (its title and description given) or an image.",
                        Fields =
                        [
                            new ConnectorField("text", "What it says", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("link", "A link shown below it", Place: ConnectorFieldPlace.None),
                            new ConnectorField("link_title", "The link's title", Place: ConnectorFieldPlace.None),
                            new ConnectorField("link_description", "The link's description", Place: ConnectorFieldPlace.None),
                            ConnectorFiles.Given with { Description = "An image: a file of the workspace (JPG, PNG or GIF); the link's picture when a link is given" },
                            new ConnectorField("alt", "The image described, for those who cannot see it", Place: ConnectorFieldPlace.None) { Label = "Image description" },
                            new ConnectorField("visibility", "Who sees it", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("PUBLIC", "Everyone"), ("CONNECTIONS", "Connections only")], DefaultValue = "PUBLIC" },
                        ],
                        Run = CreateAsync,
                    },
                    new ConnectorOperation
                    {
                        Id = "comment",
                        Label = "Comment",
                        Description = "Comments on a post as the member.",
                        Fields = [PostUrn, new ConnectorField("text", "What it says", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Required = true }],
                        Run = async (call, ct) =>
                        {
                            string post = call.Inputs.Require("post_urn");
                            JsonObject comment = new() { ["actor"] = await AuthorAsync(call.Session, ct).ConfigureAwait(false), ["object"] = post, ["message"] = new JsonObject { ["text"] = call.Inputs.Require("text") } };
                            (JsonNode? json, string? id) = await call.Session.SendReadingHeaderAsync(HttpMethod.Post, $"rest/socialActions/{Uri.EscapeDataString(post)}/comments", null, comment, "x-restli-id", retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(json?.DeepClone() ?? new JsonObject { ["id"] = id, ["post"] = post }, 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "delete",
                        Label = "Delete",
                        Description = "Deletes one of the member's posts.",
                        Fields = [PostUrn],
                        Run = async (call, ct) =>
                        {
                            string post = call.Inputs.Require("post_urn");
                            await call.Session.SendAsync(HttpMethod.Delete, $"rest/posts/{Uri.EscapeDataString(post)}", null, null, new Dictionary<string, string> { ["X-RestLi-Method"] = "DELETE" }, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(new JsonObject { ["deleted"] = post }, 1);
                        },
                    },
                ]
            ),
        ],
    };

    private static async Task<ConnectorOutcome> CreateAsync(ConnectorCall call, CancellationToken ct)
    {
        string author = await AuthorAsync(call.Session, ct).ConfigureAwait(false);
        JsonObject post = new()
        {
            ["author"] = author,
            ["commentary"] = Little(call.Inputs.Require("text")),
            ["visibility"] = call.Inputs.Text("visibility") ?? "PUBLIC",
            ["distribution"] = new JsonObject { ["feedDistribution"] = "MAIN_FEED", ["targetEntities"] = new JsonArray(), ["thirdPartyDistributionChannels"] = new JsonArray() },
            ["lifecycleState"] = "PUBLISHED",
            ["isReshareDisabledByAuthor"] = false,
        };
        string? image = await ConnectorFiles.GivenAsync(call, ct).ConfigureAwait(false) is { } file ? await ImageAsync(call.Session, author, file, ct).ConfigureAwait(false) : null;
        if (call.Inputs.Text("link") is { } link)
        {
            // LinkedIn does not read the page: its title is given, the page's address when none is.
            JsonObject article = new() { ["source"] = link, ["title"] = call.Inputs.Text("link_title") ?? link };
            if (call.Inputs.Text("link_description") is { } description)
                article["description"] = description;
            if (image is not null)
                article["thumbnail"] = image;
            post["content"] = new JsonObject { ["article"] = article };
        }
        else if (image is not null)
        {
            post["content"] = new JsonObject { ["media"] = new JsonObject { ["id"] = image, ["altText"] = call.Inputs.Text("alt") ?? string.Empty } };
        }

        (_, string? urn) = await call.Session.SendReadingHeaderAsync(HttpMethod.Post, "rest/posts", null, post, "x-restli-id", retryAll: false, ct).ConfigureAwait(false);
        return new ConnectorOutcome(new JsonObject { ["id"] = urn, ["url"] = urn is null ? null : $"https://www.linkedin.com/feed/update/{urn}/" }, 1);
    }

    private static async Task<string> ImageAsync(ConnectorSession session, string author, GivenFile file, CancellationToken ct)
    {
        if (file.MimeType is not ("image/jpeg" or "image/png" or "image/gif"))
            throw new ConnectorException($"'{file.Name}' is not an image LinkedIn takes: give a JPG, PNG or GIF.");
        JsonNode? started = await session.SendAsync(HttpMethod.Post, "rest/images?action=initializeUpload", null, new JsonObject { ["initializeUploadRequest"] = new JsonObject { ["owner"] = author } }, retryAll: false, ct).ConfigureAwait(false);
        string upload = ConnectorJson.Text(started?["value"]?["uploadUrl"]) ?? throw new ConnectorException("LinkedIn gave no address to upload the image to.");
        string image = ConnectorJson.Text(started?["value"]?["image"]) ?? throw new ConnectorException("LinkedIn gave the upload without the image's URN.");
        await session.SendContentAsync(HttpMethod.Put, upload, null, () =>
        {
            ByteArrayContent bytes = new(file.Bytes);
            bytes.Headers.ContentType = new MediaTypeHeaderValue(file.MimeType);
            return bytes;
        }, retryAll: false, ct).ConfigureAwait(false);
        return image;
    }

    private static async Task<string> AuthorAsync(ConnectorSession session, CancellationToken ct) =>
        "urn:li:person:" + (ConnectorJson.Text((await session.SendAsync(HttpMethod.Get, "v2/userinfo", null, null, retryAll: true, ct).ConfigureAwait(false))?["sub"])
            ?? throw new ConnectorException("LinkedIn gave the member without their ID: the token needs the scopes openid and profile."));

    /// <summary>A text as LinkedIn's "little" format reads it: its reserved characters escaped, so they are shown as written.</summary>
    public static string Little(string text) => Reserved().Replace(text, @"\$0");

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["message"]);
        return reply.Status switch
        {
            401 => "LinkedIn refused the token: it lasts 60 days. Make one again with LinkedIn's token generator (scopes openid, profile, w_member_social) and save it on the connection.",
            403 => "LinkedIn says this token may not do this: it needs the scope w_member_social (the product Share on LinkedIn on the app).",
            426 => "LinkedIn no longer takes this version of its API: Agentivity must be updated.",
            429 => "LinkedIn's daily limit for this member or app is reached. Try again tomorrow.",
            _ => said is null ? ConnectorJson.StatusMessage("LinkedIn", reply) : $"LinkedIn: {said}",
        };
    }

    [GeneratedRegex(@"[\\|{}@\[\]()<>#*_~]")]
    private static partial Regex Reserved();
}

/// <summary>Bluesky's API, shared by its step and its agent tool.</summary>
public sealed class BlueskyService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(BlueskyOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

/// <summary>Mastodon's API, shared by its step and its agent tool.</summary>
public sealed class MastodonService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(MastodonOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

/// <summary>LinkedIn's API, shared by its step and its agent tool.</summary>
public sealed class LinkedInService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(LinkedInOperations.Definition, credentialsService, httpClientFactory, logger, configuration);
