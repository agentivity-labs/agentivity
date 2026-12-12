using System.Globalization;
using System.Text.Json.Nodes;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>
/// Stripe's API, pinned to the version read on 2026-11-10 so that its answers keep their shape whatever the account's default. It reads
/// forms, not JSON, and answers in JSON. A test key (sk_test_, rk_test_) works on test data only.
/// </summary>
public static class StripeOperations
{
    public const string TemplateId = "stripe";

    internal const string Version = "2026-10-28.endive";
    private const string Prices = "prices";

    private static readonly ConnectorPagination Pages = new("data", string.Empty, "starting_after", "limit", 100) { CursorFromLastItem = "id", HasMorePath = "has_more" };
    private static readonly ConnectorPagination SearchPages = new("data", "next_page", "page", "limit", 100);

    private static readonly ConnectorField CustomerId = new("customer_id", "The customer's ID, cus_…", Place: ConnectorFieldPlace.Path) { Required = true };
    private static readonly ConnectorField Metadata = new("metadata", "Your own keys and values stored on it, up to 50: {\"plan\": \"pro\"}", ConnectorFieldKind.Json);
    private static readonly ConnectorField OfCustomer = new("customer", "Only those of this customer: its ID, cus_…", Place: ConnectorFieldPlace.Query);

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "stripe",
        DisplayName = "Stripe",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.stripe.com/v1",
        BodyFormat = ConnectorBodyFormat.Form,
        Headers = new Dictionary<string, string> { ["Stripe-Version"] = Version },
        ConnectionTest = new ConnectorSessionTest(
            "balance",
            answer => answer?["livemode"] is JsonValue live && live.TryGetValue(out bool isLive) && isLive
                ? "Connected to Stripe in live mode: payment links and changes are real."
                : "Connected to Stripe in test mode."
        ),
        Failure = Failure,
        Lists =
        [
            new ConnectorList
            {
                Id = Prices,
                Path = "prices",
                Query = new Dictionary<string, string> { ["active"] = "true" },
                Pagination = Pages,
                ValuePath = "id",
                Label = PriceLabel,
            },
        ],
        Resources =
        [
            new ConnectorResource(
                "customer",
                "Customer",
                [
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Creates a customer.",
                        Method = HttpMethod.Post,
                        Path = "customers",
                        Fields = CustomerFields,
                    },
                    new ConnectorOperation
                    {
                        Id = "update",
                        Label = "Update",
                        Description = "Changes a customer.",
                        Method = HttpMethod.Post,
                        Path = "customers/{customer_id}",
                        Fields = [CustomerId, .. CustomerFields],
                    },
                    new ConnectorOperation
                    {
                        Id = "get",
                        Label = "Read",
                        Description = "Reads a customer by ID.",
                        Path = "customers/{customer_id}",
                        Fields = [CustomerId],
                    },
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists customers, the newest first, or only those with a given email address.",
                        Path = "customers",
                        Fields = [new ConnectorField("email", "The customer's email address", Place: ConnectorFieldPlace.Query)],
                        Pagination = Pages,
                    },
                    new ConnectorOperation
                    {
                        Id = "search",
                        Label = "Search",
                        Description = "Finds customers with Stripe's search syntax. A new customer can take a minute to appear in the results.",
                        Path = "customers/search",
                        Fields = [new ConnectorField("search_query", "Stripe's search syntax: email:'anna@acme.co', or name~'Acme' AND metadata['plan']:'pro'", Place: ConnectorFieldPlace.Query) { Required = true, Target = "query" }],
                        Pagination = SearchPages,
                    },
                    new ConnectorOperation
                    {
                        Id = "delete",
                        Label = "Delete",
                        Description = "Deletes a customer permanently and cancels their subscriptions.",
                        Method = HttpMethod.Delete,
                        Path = "customers/{customer_id}",
                        Fields = [CustomerId],
                    },
                ]
            ),
            new ConnectorResource(
                "payment",
                "Payment",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists payments (Stripe's PaymentIntents), the newest first.",
                        Path = "payment_intents",
                        Fields = [OfCustomer],
                        Pagination = Pages,
                    },
                    new ConnectorOperation
                    {
                        Id = "get",
                        Label = "Read",
                        Description = "Reads a payment by ID: its amount, its status and its customer.",
                        Path = "payment_intents/{payment_id}",
                        Fields = [new ConnectorField("payment_id", "The payment's ID, pi_…", Place: ConnectorFieldPlace.Path) { Required = true }],
                    },
                ]
            ),
            new ConnectorResource(
                "payment_link",
                "Payment link",
                [
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Creates a link to a Stripe payment page for a price, to send to a customer.",
                        Method = HttpMethod.Post,
                        Path = "payment_links",
                        Fields =
                        [
                            new ConnectorField("price", "The price to pay: its ID, price_…", Place: ConnectorFieldPlace.None) { Required = true, List = Prices },
                            new ConnectorField("quantity", "How many units", ConnectorFieldKind.Number, ConnectorFieldPlace.None) { DefaultValue = 1 },
                            Metadata,
                        ],
                        ShapeBody = (call, body) =>
                        {
                            body["line_items"] = new JsonArray(new JsonObject { ["price"] = call.Inputs.Require("price"), ["quantity"] = call.Inputs.Number("quantity") ?? 1 });
                            return body;
                        },
                    },
                ]
            ),
            new ConnectorResource(
                "invoice",
                "Invoice",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists invoices, the newest first, for a customer or with a given status.",
                        Path = "invoices",
                        Fields =
                        [
                            OfCustomer,
                            new ConnectorField("status", "Only the invoices with this status", ConnectorFieldKind.Choice, ConnectorFieldPlace.Query)
                            {
                                Choices = [("draft", "Draft"), ("open", "Open"), ("paid", "Paid"), ("uncollectible", "Uncollectible"), ("void", "Void")],
                            },
                        ],
                        Pagination = Pages,
                    },
                ]
            ),
            new ConnectorResource("balance", "Balance", [new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads the account's balance: what is available and what is pending, by currency.", Path = "balance" }]),
        ],
    };

    private static IReadOnlyList<ConnectorField> CustomerFields =>
    [
        new ConnectorField("email", "The customer's email address", Place: ConnectorFieldPlace.Body),
        new ConnectorField("name", "The customer's or the company's name"),
        new ConnectorField("phone", "The phone number"),
        new ConnectorField("description", "An internal note on the customer, for your team"),
        Metadata,
    ];

    // Amounts come in the currency's smallest unit; these currencies have none below one.
    private static readonly HashSet<string> WholeCurrencies = ["bif", "clp", "djf", "gnf", "jpy", "kmf", "krw", "mga", "pyg", "rwf", "ugx", "vnd", "vuv", "xaf", "xof", "xpf"];

    /// <summary>An amount in the currency's smallest unit, as the amount it is: 4900 EUR is 49.</summary>
    internal static decimal Amount(long units, string currency) => WholeCurrencies.Contains(currency.ToLowerInvariant()) ? units : units / 100m;

    private static string? PriceLabel(JsonNode item)
    {
        string name = ConnectorJson.Text(item["nickname"]) ?? ConnectorJson.Text(item["lookup_key"]) ?? ConnectorJson.Text(item["id"]) ?? string.Empty;
        string currency = ConnectorJson.Text(item["currency"]) ?? string.Empty;
        if (item["unit_amount"] is not JsonValue amount || !amount.TryGetValue(out long units))
        {
            return name;
        }

        decimal value = Amount(units, currency);
        string every = ConnectorJson.Text(item["recurring"]?["interval"]) is { } interval ? $" / {interval}" : string.Empty;
        return $"{name}: {value.ToString("0.##", CultureInfo.InvariantCulture)} {currency.ToUpperInvariant()}{every}";
    }

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300 || reply.Json?["error"] is not JsonObject error)
        {
            return null;
        }

        string? said = ConnectorJson.Text(error["message"]);
        return reply.Status switch
        {
            401 => "Stripe refused the key. Copy it again from the Developers page, API keys.",
            403 => $"This key is not allowed to do this. Give the restricted key the permission it lacks. {said}",
            _ => said is null ? null : $"Stripe: {said}",
        };
    }
}

/// <summary>Stripe's API, shared by its step and its agent tool.</summary>
public sealed class StripeService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(StripeOperations.Definition, credentialsService, httpClientFactory, logger, configuration);
