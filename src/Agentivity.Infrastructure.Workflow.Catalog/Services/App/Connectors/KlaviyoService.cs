using System.Globalization;
using System.Text.Json.Nodes;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>
/// Klaviyo's API, revision 2026-10-15 (read 2026-11-19), with a private API key (pk_…): profiles, lists and their subscriptions,
/// events (what a customer did, for Klaviyo's flows) and campaigns. Klaviyo speaks JSON:API: each object is data with its type,
/// its attributes and its relationships; a list's next page is a whole address in links.next. Klaviyo's webhooks are offered by the
/// API to its Advanced KDP accounts only: no trigger.
/// </summary>
public static class KlaviyoOperations
{
    public const string TemplateId = "klaviyo";
    internal const string Lists = "lists";

    private const string Api = "https://a.klaviyo.com/api/";

    private static readonly ConnectorField Email = new("email", "Their email address", Place: ConnectorFieldPlace.None);
    private static readonly ConnectorField Phone = new("phone_number", "Their phone number, international: +33612345678", Place: ConnectorFieldPlace.None);
    private static readonly ConnectorField ListId = new("list_id", "The list", Place: ConnectorFieldPlace.None) { Required = true, List = Lists };
    private static readonly ConnectorField Properties = new("properties", "Properties of your own, by name: {\"plan\": \"pro\"}", ConnectorFieldKind.Json, ConnectorFieldPlace.None);

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "klaviyo",
        DisplayName = "Klaviyo",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://a.klaviyo.com/api",
        Auth = new ConnectorAuth("Klaviyo-API-Key"),
        JsonMediaType = "application/vnd.api+json",
        Headers = new Dictionary<string, string> { ["revision"] = "2026-10-15", ["Accept"] = "application/vnd.api+json" },
        ConnectionTest = new ConnectorSessionTest("accounts", answer => $"Connected to Klaviyo: {ConnectorJson.Text(answer?["data"]?[0]?["attributes"]?["contact_information"]?["organization_name"]) ?? "this account"}."),
        Failure = Failure,
        Lists =
        [
            // Klaviyo gives lists 10 at a time; a page is enough to choose from, past it the ID is typed.
            new ConnectorList { Id = Lists, Path = "lists", Pagination = new ConnectorPagination("data", string.Empty, string.Empty, string.Empty, ConnectorListResult.MaxItems), ValuePath = "id", Label = item => ConnectorJson.Text(item["attributes"]?["name"]) },
        ],
        Resources =
        [
            new ConnectorResource(
                "profile",
                "Profile",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the profiles, or finds one by email address: their ID, email, phone, name and properties.",
                        Fields = [Email with { Description = "Only this email address" }],
                        Pagination = new ConnectorPagination("data", "links.next", string.Empty, string.Empty, 100),
                        ReadOnly = true,
                        Run = (call, ct) =>
                        {
                            Dictionary<string, string> query = new() { ["page[size]"] = "100" };
                            if (call.Inputs.Text("email") is { } email)
                                query["filter"] = $"equals(email,'{email.Replace("'", "\\'", StringComparison.Ordinal)}')";
                            return PagesAsync(call, "profiles", query, ct);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "get",
                        Label = "Read",
                        Description = "Reads a profile: its email, phone, name, location, properties and subscriptions.",
                        Fields = [new ConnectorField("profile_id", "The profile: its Klaviyo ID", Place: ConnectorFieldPlace.None) { Required = true }],
                        ReadOnly = true,
                        Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, $"profiles/{Uri.EscapeDataString(call.Inputs.Require("profile_id"))}", new Dictionary<string, string> { ["additional-fields[profile]"] = "subscriptions" }, null, retryAll: true, ct).ConfigureAwait(false))?["data"]?.DeepClone(), 1),
                    },
                    new ConnectorOperation
                    {
                        Id = "upsert",
                        Label = "Create or update",
                        Description = "Adds a profile, or updates the one with this email address, phone or external ID. It does not subscribe them to marketing: use Subscribe for that.",
                        Fields =
                        [
                            Email,
                            Phone,
                            new ConnectorField("external_id", "Their ID in your own system", Place: ConnectorFieldPlace.None),
                            new ConnectorField("first_name", "Their first name", Place: ConnectorFieldPlace.None),
                            new ConnectorField("last_name", "Their last name", Place: ConnectorFieldPlace.None),
                            Properties,
                        ],
                        Run = async (call, ct) =>
                        {
                            JsonObject attributes = [];
                            foreach (string name in new[] { "email", "phone_number", "external_id", "first_name", "last_name" })
                            {
                                if (call.Inputs.Text(name) is { } value)
                                    attributes[name] = value;
                            }

                            if (!attributes.ContainsKey("email") && !attributes.ContainsKey("phone_number") && !attributes.ContainsKey("external_id"))
                                throw new ConnectorException("Give the profile's email address, phone number or external ID.");
                            if (call.Inputs.Json("properties") is JsonObject properties)
                                attributes["properties"] = properties;
                            JsonNode? answer = await call.Session.SendAsync(HttpMethod.Post, "profile-import", null, new JsonObject { ["data"] = new JsonObject { ["type"] = "profile", ["attributes"] = attributes } }, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(answer?["data"]?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "subscribe",
                        Label = "Subscribe to a list",
                        Description = "Subscribes a person to a list, with their consent to marketing by email (and by SMS when a phone number is given). Use it only for people who agreed.",
                        Fields = [ListId, Email with { Required = true }, Phone],
                        Run = async (call, ct) =>
                        {
                            JsonObject subscriptions = new() { ["email"] = new JsonObject { ["marketing"] = new JsonObject { ["consent"] = "SUBSCRIBED" } } };
                            JsonObject attributes = new() { ["email"] = call.Inputs.Require("email"), ["subscriptions"] = subscriptions };
                            if (call.Inputs.Text("phone_number") is { } phone)
                            {
                                attributes["phone_number"] = phone;
                                subscriptions["sms"] = new JsonObject { ["marketing"] = new JsonObject { ["consent"] = "SUBSCRIBED" } };
                            }

                            JsonObject job = new()
                            {
                                ["type"] = "profile-subscription-bulk-create-job",
                                ["attributes"] = new JsonObject { ["profiles"] = new JsonObject { ["data"] = new JsonArray(new JsonObject { ["type"] = "profile", ["attributes"] = attributes }) } },
                                ["relationships"] = new JsonObject { ["list"] = new JsonObject { ["data"] = new JsonObject { ["type"] = "list", ["id"] = call.Inputs.Require("list_id") } } },
                            };
                            await call.Session.SendAsync(HttpMethod.Post, "profile-subscription-bulk-create-jobs", null, new JsonObject { ["data"] = job }, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(new JsonObject { ["subscribed"] = true, ["email"] = call.Inputs.Require("email"), ["list_id"] = call.Inputs.Require("list_id") }, 1);
                        },
                    },
                ]
            ),
            new ConnectorResource("list", "List", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the lists: their ID and name.", Pagination = new ConnectorPagination("data", "links.next", string.Empty, string.Empty, 10), ReadOnly = true, Run = (call, ct) => PagesAsync(call, "lists", [], ct) }]),
            new ConnectorResource(
                "event",
                "Event",
                [
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Track",
                        Description = "Says that a person did something (Placed Order, Started Trial, your own metric), for Klaviyo's flows and segments. The metric is made when new.",
                        Fields =
                        [
                            new ConnectorField("metric", "What they did: the metric's name", Place: ConnectorFieldPlace.None) { Required = true, Placeholder = "Started Trial" },
                            Email with { Required = true },
                            new ConnectorField("value", "Its value in money, when it has one", ConnectorFieldKind.Number, ConnectorFieldPlace.None),
                            Properties with { Description = "What it is about, by name: {\"plan\": \"pro\", \"items\": 3}" },
                            new ConnectorField("unique_id", "An ID of its own, so the same event is never counted twice", Place: ConnectorFieldPlace.None),
                        ],
                        Run = async (call, ct) =>
                        {
                            JsonObject attributes = new()
                            {
                                ["properties"] = call.Inputs.Json("properties") as JsonObject ?? [],
                                ["metric"] = new JsonObject { ["data"] = new JsonObject { ["type"] = "metric", ["attributes"] = new JsonObject { ["name"] = call.Inputs.Require("metric") } } },
                                ["profile"] = new JsonObject { ["data"] = new JsonObject { ["type"] = "profile", ["attributes"] = new JsonObject { ["email"] = call.Inputs.Require("email") } } },
                                ["time"] = DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                            };
                            // Read as text: a whole number would lose the cents.
                            if (double.TryParse(call.Inputs.Text("value"), NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
                                attributes["value"] = value;
                            if (call.Inputs.Text("unique_id") is { } unique)
                                attributes["unique_id"] = unique;
                            await call.Session.SendAsync(HttpMethod.Post, "events", null, new JsonObject { ["data"] = new JsonObject { ["type"] = "event", ["attributes"] = attributes } }, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(new JsonObject { ["tracked"] = true, ["metric"] = call.Inputs.Require("metric") }, 1);
                        },
                    },
                ]
            ),
            new ConnectorResource(
                "campaign",
                "Campaign",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the email campaigns, the latest first: their name, status and when they were sent.",
                        Pagination = new ConnectorPagination("data", "links.next", string.Empty, string.Empty, 100),
                        ReadOnly = true,
                        Run = (call, ct) => PagesAsync(call, "campaigns", new() { ["filter"] = "equals(messages.channel,'email')", ["sort"] = "-created_at" }, ct),
                    },
                ]
            ),
        ],
    };

    // Each page names the next by its whole address: it is followed as given, on Klaviyo's own host only.
    private static async Task<ConnectorOutcome> PagesAsync(ConnectorCall call, string path, Dictionary<string, string> query, CancellationToken ct)
    {
        int wanted = call.Inputs.All ? 10_000 : Math.Max(call.Inputs.Limit, 1);
        JsonArray found = [];
        string? next = path;
        IReadOnlyDictionary<string, string>? parameters = query;
        while (next is not null && found.Count < wanted)
        {
            JsonNode? page = await call.Session.SendAsync(HttpMethod.Get, next, parameters, null, retryAll: true, ct).ConfigureAwait(false);
            foreach (JsonNode? item in page?["data"] as JsonArray ?? [])
                found.Add(item?.DeepClone());
            next = ConnectorJson.Text(page?["links"]?["next"]) is { } address && address.StartsWith(Api, StringComparison.Ordinal) ? address[Api.Length..] : null;
            parameters = null;
        }

        while (found.Count > wanted)
            found.RemoveAt(found.Count - 1);
        return new ConnectorOutcome(found, found.Count, HasMore: next is not null);
    }

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["errors"]?[0]?["detail"]) ?? ConnectorJson.Text(reply.Json?["errors"]?[0]?["title"]);
        return reply.Status switch
        {
            401 => "Klaviyo refused the key. Make a private API key in Klaviyo: Settings, Account, API keys.",
            403 => $"Klaviyo does not allow this to this key{(said is null ? "" : $": {said}")}. Give the key the scope it needs (profiles, lists, events, campaigns).",
            404 => "Klaviyo cannot find this profile or list. Check its ID.",
            _ => said is null ? ConnectorJson.StatusMessage("Klaviyo", reply) : $"Klaviyo: {said}",
        };
    }
}

/// <summary>Klaviyo's API, shared by its step and its agent tool.</summary>
public sealed class KlaviyoService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(KlaviyoOperations.Definition, credentialsService, httpClientFactory, logger, configuration);
