using System.Globalization;
using System.Text.Json.Nodes;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>
/// Paddle Billing's API (read 2026-12-02), live or sandbox, with an API key (Bearer, Paddle-Version 1): products, prices, customers,
/// subscriptions (paused, resumed, canceled), transactions and their invoices, and refunds (adjustments). Lists go by cursor (after the
/// last ID). Its triggers are notification destinations made by API, each signed with its own secret.
/// </summary>
public static class PaddleOperations
{
    public const string TemplateId = "paddle";

    private static readonly ConnectorField SubscriptionId = new("subscription_id", "The subscription: its ID (sub_…)", Place: ConnectorFieldPlace.Path) { Required = true };
    private static readonly ConnectorField TransactionId = new("transaction_id", "The transaction: its ID (txn_…)", Place: ConnectorFieldPlace.Path) { Required = true };
    private static readonly ConnectorField CustomerId = new("customer_id", "The customer: their ID (ctm_…)", Place: ConnectorFieldPlace.Path) { Required = true };
    private static readonly ConnectorField EffectiveFrom = new("effective_from", "When", ConnectorFieldKind.Choice, ConnectorFieldPlace.Body) { Choices = [("next_billing_period", "At the end of the period paid"), ("immediately", "Now")], DefaultValue = "next_billing_period" };

    private static ConnectorPagination Pages(int size) => new("data", string.Empty, "after", "per_page", size) { CursorFromLastItem = "id", HasMorePath = "meta.pagination.has_more" };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "paddle",
        DisplayName = "Paddle",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.paddle.com",
        Region = new ConnectorRegion("environment", [("live", "https://api.paddle.com"), ("sandbox", "https://sandbox-api.paddle.com")]),
        Headers = new Dictionary<string, string> { ["Paddle-Version"] = "1" },
        ConnectionTest = new ConnectorSessionTest("event-types", _ => "Connected to Paddle."),
        Failure = Failure,
        Lists =
        [
            new ConnectorList { Id = "products", Path = "products", Query = new Dictionary<string, string> { ["status"] = "active" }, Pagination = Pages(200), ValuePath = "id", Label = item => ConnectorJson.Text(item["name"]) },
        ],
        Resources =
        [
            new ConnectorResource(
                "product",
                "Product",
                [
                    new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the products: their ID, name, description, tax category and status.", Path = "products", Fields = [new ConnectorField("status", "Only these", ConnectorFieldKind.Choice, ConnectorFieldPlace.Query) { Choices = [("active", "Active"), ("archived", "Archived")] }], Pagination = Pages(200) },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Adds a product; its prices are added after.",
                        Path = "products",
                        Method = HttpMethod.Post,
                        ResultPath = "data",
                        Fields =
                        [
                            new ConnectorField("name", "Its name") { Required = true },
                            new ConnectorField("tax_category", "What it is, for its taxes", ConnectorFieldKind.Choice) { Required = true, Choices = [("standard", "Standard"), ("saas", "Software as a service"), ("digital-goods", "Digital goods"), ("ebooks", "E-books"), ("software-programming-services", "Software programming services"), ("professional-services", "Professional services"), ("implementation-services", "Implementation services"), ("training-services", "Training services"), ("website-hosting", "Website hosting")] },
                            new ConnectorField("description", "Its description"),
                        ],
                    },
                ]
            ),
            new ConnectorResource(
                "price",
                "Price",
                [
                    new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the prices, or a product's: their ID, amount, currency, billing cycle and trial.", Path = "prices", Fields = [new ConnectorField("product_id", "Only this product's", Place: ConnectorFieldPlace.Query) { List = "products" }], Pagination = Pages(200) },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Adds a price to a product: once, or each day, week, month or year.",
                        Fields =
                        [
                            new ConnectorField("product_id", "The product", Place: ConnectorFieldPlace.None) { Required = true, List = "products" },
                            new ConnectorField("description", "What it is, for the team: Monthly, Pro", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("amount", "Its amount: 49.00", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("currency", "Its currency: EUR", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("interval", "Billed", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("once", "Once"), ("day", "Each day"), ("week", "Each week"), ("month", "Each month"), ("year", "Each year")], DefaultValue = "once" },
                        ],
                        Run = async (call, ct) =>
                        {
                            string currency = call.Inputs.Require("currency").ToUpperInvariant();
                            JsonObject price = new()
                            {
                                ["product_id"] = call.Inputs.Require("product_id"),
                                ["description"] = call.Inputs.Require("description"),
                                ["unit_price"] = new JsonObject { ["amount"] = ConnectorMoney.Minor(call.Inputs.Require("amount"), currency).ToString(CultureInfo.InvariantCulture), ["currency_code"] = currency },
                            };
                            if (call.Inputs.Text("interval") is { } interval && interval != "once")
                                price["billing_cycle"] = new JsonObject { ["interval"] = interval, ["frequency"] = 1 };
                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, "prices", null, price, retryAll: false, ct).ConfigureAwait(false))?["data"]?.DeepClone(), 1);
                        },
                    },
                ]
            ),
            new ConnectorResource(
                "customer",
                "Customer",
                [
                    new ConnectorOperation { Id = "list", Label = "Find", Description = "Finds customers by email address, or by words of their name or email: their ID, name, email and status.", Path = "customers", Fields = [new ConnectorField("email", "Their email address", Place: ConnectorFieldPlace.Query), new ConnectorField("search", "Words of their name or email", Place: ConnectorFieldPlace.Query)], Pagination = Pages(200) },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a customer: their name, email, locale and status.", Path = "customers/{customer_id}", Fields = [CustomerId], ResultPath = "data" },
                    new ConnectorOperation { Id = "create", Label = "Create", Description = "Adds a customer.", Path = "customers", Method = HttpMethod.Post, ResultPath = "data", Fields = [new ConnectorField("email", "Their email address") { Required = true }, new ConnectorField("name", "Their name")] },
                ]
            ),
            new ConnectorResource(
                "subscription",
                "Subscription",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the subscriptions, or a customer's: their ID, status, items, next billing and scheduled change.",
                        Path = "subscriptions",
                        Fields = [new ConnectorField("customer_id", "Only this customer's: their ID (ctm_…)", Place: ConnectorFieldPlace.Query), new ConnectorField("status", "Only these", ConnectorFieldKind.Choice, ConnectorFieldPlace.Query) { Choices = [("active", "Active"), ("trialing", "Trialing"), ("past_due", "Past due"), ("paused", "Paused"), ("canceled", "Canceled")] }],
                        Pagination = Pages(200),
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a subscription: its status, items, customer, billing period and scheduled change.", Path = "subscriptions/{subscription_id}", Fields = [SubscriptionId], ResultPath = "data" },
                    new ConnectorOperation { Id = "pause", Label = "Pause", Description = "Pauses a subscription, at the end of the period paid or now.", Method = HttpMethod.Post, Path = "subscriptions/{subscription_id}/pause", Fields = [SubscriptionId, EffectiveFrom], ResultPath = "data" },
                    new ConnectorOperation { Id = "resume", Label = "Resume", Description = "Resumes a paused subscription now: a new billing period starts.", Method = HttpMethod.Post, Path = "subscriptions/{subscription_id}/resume", Fields = [SubscriptionId], ShapeBody = (_, body) => { body["effective_from"] = "immediately"; return body; }, ResultPath = "data" },
                    new ConnectorOperation { Id = "cancel", Label = "Cancel", Description = "Cancels a subscription, at the end of the period paid or now. A canceled subscription cannot come back.", Method = HttpMethod.Post, Path = "subscriptions/{subscription_id}/cancel", Fields = [SubscriptionId, EffectiveFrom], ResultPath = "data" },
                ]
            ),
            new ConnectorResource(
                "transaction",
                "Transaction",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the transactions (payments), newest first, or a customer's or subscription's: their ID, status, totals, items and dates.",
                        Path = "transactions?order_by=created_at[DESC]",
                        Fields = [new ConnectorField("customer_id", "Only this customer's: their ID (ctm_…)", Place: ConnectorFieldPlace.Query), new ConnectorField("subscription_id", "Only this subscription's: its ID (sub_…)", Place: ConnectorFieldPlace.Query), new ConnectorField("status", "Only these", ConnectorFieldKind.Choice, ConnectorFieldPlace.Query) { Choices = [("completed", "Completed"), ("paid", "Paid"), ("billed", "Billed"), ("past_due", "Past due"), ("canceled", "Canceled")] }],
                        Pagination = Pages(30),
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a transaction: its status, customer, items, totals and payments.", Path = "transactions/{transaction_id}", Fields = [TransactionId], ResultPath = "data" },
                    new ConnectorOperation { Id = "invoice", Label = "Invoice", Description = "Gives the address of a billed or completed transaction's invoice (a PDF), good for an hour.", Path = "transactions/{transaction_id}/invoice", Fields = [TransactionId], ResultPath = "data" },
                ]
            ),
            new ConnectorResource(
                "refund",
                "Refund",
                [
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Refunds a completed transaction in full, or part of one of its items. A live refund waits for Paddle's approval.",
                        Fields =
                        [
                            new ConnectorField("transaction_id", "The transaction: its ID (txn_…)", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("reason", "Why", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("item_id", "Only part of this item: its ID (txnitm_…)", Place: ConnectorFieldPlace.None),
                            new ConnectorField("amount", "The part refunded: 10.00", Place: ConnectorFieldPlace.None),
                        ],
                        Run = async (call, ct) =>
                        {
                            JsonObject adjustment = new() { ["action"] = "refund", ["transaction_id"] = call.Inputs.Require("transaction_id"), ["reason"] = call.Inputs.Require("reason") };
                            if (call.Inputs.Text("amount") is { } amount)
                            {
                                string item = call.Inputs.Text("item_id") ?? throw new ConnectorException("A part refund names the item: its ID (txnitm_…), from the transaction.");
                                JsonObject transaction = (await call.Session.SendAsync(HttpMethod.Get, $"transactions/{Uri.EscapeDataString(call.Inputs.Require("transaction_id"))}", null, null, retryAll: true, ct).ConfigureAwait(false))?["data"] as JsonObject ?? [];
                                string currency = ConnectorJson.Text(transaction["currency_code"]) ?? "USD";
                                adjustment["type"] = "partial";
                                adjustment["items"] = new JsonArray(new JsonObject { ["item_id"] = item, ["type"] = "partial", ["amount"] = ConnectorMoney.Minor(amount, currency).ToString(CultureInfo.InvariantCulture) });
                            }
                            else
                            {
                                adjustment["type"] = "full";
                            }

                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, "adjustments", null, adjustment, retryAll: false, ct).ConfigureAwait(false))?["data"]?.DeepClone(), 1);
                        },
                    },
                ]
            ),
        ],
    };

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        JsonNode? error = reply.Json?["error"];
        string? detail = ConnectorJson.Text(error?["detail"]);
        string? fields = error?["errors"] is JsonArray wrong && wrong.Count > 0 ? string.Join("; ", wrong.Select(w => $"{ConnectorJson.Text(w?["field"])}: {ConnectorJson.Text(w?["message"])}")) : null;
        return (reply.Status, ConnectorJson.Text(error?["code"])) switch
        {
            (401, _) => "Paddle refused the API key. Check it, and that the environment (live or sandbox) is the key's own.",
            (403, _) => "This Paddle API key may not do this: give it the permission in Paddle (Developer tools, Authentication).",
            (429, _) => "Paddle takes 240 calls a minute. Try again in a minute.",
            _ => detail is null ? ConnectorJson.StatusMessage("Paddle", reply) : $"Paddle: {detail}{(fields is null ? "" : $" ({fields})")}",
        };
    }
}

/// <summary>
/// Polar's API (read 2026-12-02), production or sandbox, with an organization access token (Bearer, polar_oat_…): products, orders,
/// refunds, customers, subscriptions (canceled at the period's end or revoked now), checkout links and discounts. Lists go by page. Its
/// triggers are webhook endpoints made by API, signed as Standard Webhooks.
/// </summary>
public static class PolarOperations
{
    public const string TemplateId = "polar";

    private static readonly ConnectorPagination Pages = new("items", string.Empty, "page", "limit", 100) { PageNumber = true };
    private static readonly ConnectorField SubscriptionId = new("subscription_id", "The subscription: its ID", Place: ConnectorFieldPlace.Path) { Required = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "polar",
        DisplayName = "Polar",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.polar.sh/v1",
        Region = new ConnectorRegion("environment", [("production", "https://api.polar.sh/v1"), ("sandbox", "https://sandbox-api.polar.sh/v1")]),
        ConnectionTest = new ConnectorSessionTest("products/?limit=1", _ => "Connected to Polar: the token may read the products."),
        Failure = Failure,
        Lists =
        [
            new ConnectorList { Id = "products", Path = "products/", Query = new Dictionary<string, string> { ["is_archived"] = "false" }, Pagination = Pages, ValuePath = "id", Label = item => ConnectorJson.Text(item["name"]) },
        ],
        Resources =
        [
            new ConnectorResource(
                "product",
                "Product",
                [
                    new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the products on sale, or those with words in their name: their ID, name, prices, recurring interval and benefits.", Path = "products/?is_archived=false", Fields = [new ConnectorField("query", "Only those with these words", Place: ConnectorFieldPlace.Query) { Label = "Search" }], Pagination = Pages },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a product: its name, description, prices and benefits.", Path = "products/{product_id}", Fields = [new ConnectorField("product_id", "The product", Place: ConnectorFieldPlace.Path) { Required = true, List = "products" }] },
                ]
            ),
            new ConnectorResource(
                "order",
                "Order",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the orders, newest first, or a customer's or product's: their ID, status, amounts, customer, product and billing reason.",
                        Path = "orders/?sorting=-created_at",
                        Fields = [new ConnectorField("customer_id", "Only this customer's: their ID", Place: ConnectorFieldPlace.Query), new ConnectorField("product_id", "Only this product's", Place: ConnectorFieldPlace.Query) { List = "products" }],
                        Pagination = Pages,
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads an order: its status, amounts, taxes, customer, product, discount and billing address.", Path = "orders/{order_id}", Fields = [new ConnectorField("order_id", "The order: its ID", Place: ConnectorFieldPlace.Path) { Required = true }] },
                ]
            ),
            new ConnectorResource(
                "refund",
                "Refund",
                [
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Refunds an order, in full or in part.",
                        Fields =
                        [
                            new ConnectorField("order_id", "The order: its ID", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("amount", "The amount refunded: 10.00; the whole order when empty", Place: ConnectorFieldPlace.None),
                            new ConnectorField("reason", "Why", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("customer_request", "The customer asked"), ("duplicate", "Duplicate"), ("fraudulent", "Fraudulent"), ("service_disruption", "Service disruption"), ("satisfaction_guarantee", "Satisfaction guarantee"), ("other", "Other")], DefaultValue = "customer_request" },
                            new ConnectorField("comment", "A note", Place: ConnectorFieldPlace.None),
                            new ConnectorField("revoke_benefits", "Also take back what was bought (a one-time purchase's benefits)", ConnectorFieldKind.Boolean, ConnectorFieldPlace.None),
                        ],
                        Run = async (call, ct) =>
                        {
                            string orderId = call.Inputs.Require("order_id");
                            JsonObject order = await call.Session.SendAsync(HttpMethod.Get, $"orders/{Uri.EscapeDataString(orderId)}", null, null, retryAll: true, ct).ConfigureAwait(false) as JsonObject ?? [];
                            string currency = ConnectorJson.Text(order["currency"]) ?? "usd";
                            // The whole order is what was paid before taxes and not refunded yet: Polar refunds the taxes with it.
                            long amount = call.Inputs.Text("amount") is { } given
                                ? ConnectorMoney.Minor(given, currency)
                                : long.TryParse(ConnectorJson.Text(order["net_amount"]), out long net)
                                    ? net - (long.TryParse(ConnectorJson.Text(order["refunded_amount"]), out long refunded) ? refunded : 0)
                                    : throw new ConnectorException("Polar gave the order without its amount: give the amount to refund.");
                            if (amount <= 0)
                                throw new ConnectorException("This Polar order has nothing left to refund.");
                            JsonObject refund = new() { ["order_id"] = orderId, ["amount"] = amount, ["reason"] = call.Inputs.Text("reason") ?? "customer_request" };
                            if (call.Inputs.Text("comment") is { } comment)
                                refund["comment"] = comment;
                            if (call.Inputs.Flag("revoke_benefits") == true)
                                refund["revoke_benefits"] = true;
                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, "refunds/", null, refund, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1);
                        },
                    },
                ]
            ),
            new ConnectorResource(
                "customer",
                "Customer",
                [
                    new ConnectorOperation { Id = "list", Label = "Find", Description = "Finds customers by email address or words, or lists them: their ID, name, email and external ID.", Path = "customers/", Fields = [new ConnectorField("email", "Their email address", Place: ConnectorFieldPlace.Query), new ConnectorField("query", "Words of their name or email", Place: ConnectorFieldPlace.Query) { Label = "Search" }], Pagination = Pages },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a customer: their name, email, billing address and external ID.", Path = "customers/{customer_id}", Fields = [new ConnectorField("customer_id", "The customer: their ID", Place: ConnectorFieldPlace.Path) { Required = true }] },
                    new ConnectorOperation { Id = "create", Label = "Create", Description = "Adds a customer.", Path = "customers/", Method = HttpMethod.Post, Fields = [new ConnectorField("email", "Their email address") { Required = true }, new ConnectorField("name", "Their name"), new ConnectorField("external_id", "Their ID in your own system")] },
                ]
            ),
            new ConnectorResource(
                "subscription",
                "Subscription",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the subscriptions, or a customer's or product's: their ID, status, amount, period and whether they end at the period's end.",
                        Path = "subscriptions/",
                        Fields = [new ConnectorField("customer_id", "Only this customer's: their ID", Place: ConnectorFieldPlace.Query), new ConnectorField("product_id", "Only this product's", Place: ConnectorFieldPlace.Query) { List = "products" }, new ConnectorField("active", "Only the active ones (true) or ended ones (false)", ConnectorFieldKind.Boolean, ConnectorFieldPlace.Query)],
                        Pagination = Pages,
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a subscription: its status, customer, product, amount, period and cancellation.", Path = "subscriptions/{subscription_id}", Fields = [SubscriptionId] },
                    new ConnectorOperation
                    {
                        Id = "cancel",
                        Label = "Cancel",
                        Description = "Cancels a subscription at the end of the period paid (it can be taken back until then), or ends it now.",
                        Fields = [SubscriptionId with { Place = ConnectorFieldPlace.None }, new ConnectorField("now", "End it now instead (revoked: it cannot be taken back)", ConnectorFieldKind.Boolean, ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            string path = $"subscriptions/{Uri.EscapeDataString(call.Inputs.Require("subscription_id"))}";
                            JsonNode? answer = call.Inputs.Flag("now") == true
                                ? await call.Session.SendAsync(HttpMethod.Delete, path, null, null, retryAll: false, ct).ConfigureAwait(false)
                                : await call.Session.SendAsync(HttpMethod.Patch, path, null, new JsonObject { ["cancel_at_period_end"] = true }, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(answer?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation { Id = "uncancel", Label = "Take back the cancellation", Description = "Keeps a subscription canceled at the period's end going, before that end.", Method = HttpMethod.Patch, Path = "subscriptions/{subscription_id}", Fields = [SubscriptionId], ShapeBody = (_, body) => { body["cancel_at_period_end"] = false; return body; } },
                ]
            ),
            new ConnectorResource(
                "checkout",
                "Checkout",
                [
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Makes a checkout for products, to send to a buyer: its url is the payment page.",
                        Fields =
                        [
                            new ConnectorField("product_ids", "The products offered: their IDs, separated by commas (the first is chosen)", Place: ConnectorFieldPlace.None) { Required = true, List = "products", Label = "Products" },
                            new ConnectorField("customer_email", "The buyer's email address, filled in", Place: ConnectorFieldPlace.None),
                            new ConnectorField("success_url", "Where the buyer goes once paid", Place: ConnectorFieldPlace.None),
                            new ConnectorField("discount_id", "A discount applied: its ID", Place: ConnectorFieldPlace.None),
                        ],
                        Run = async (call, ct) =>
                        {
                            JsonObject checkout = new() { ["products"] = new JsonArray([.. call.Inputs.Require("product_ids").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(p => (JsonNode)p)]) };
                            foreach (string name in new[] { "customer_email", "success_url", "discount_id" })
                            {
                                if (call.Inputs.Text(name) is { } value)
                                    checkout[name] = value;
                            }

                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, "checkouts/", null, checkout, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1);
                        },
                    },
                ]
            ),
            new ConnectorResource(
                "discount",
                "Discount",
                [
                    new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the discounts: their ID, name, code, amount, duration and redemptions.", Path = "discounts/", Pagination = Pages },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Makes a discount: a percentage or an amount off, once, for some months or for ever, with a code buyers type or none.",
                        Fields =
                        [
                            new ConnectorField("name", "Its name, shown to buyers", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("code", "The code buyers type: WELCOME10", Place: ConnectorFieldPlace.None),
                            new ConnectorField("percent", "Its percentage off: 10", Place: ConnectorFieldPlace.None),
                            new ConnectorField("amount", "Or its amount off: 5.00", Place: ConnectorFieldPlace.None),
                            new ConnectorField("currency", "The amount's currency: usd", Place: ConnectorFieldPlace.None) { DefaultValue = "usd" },
                            new ConnectorField("duration", "For a subscription", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("once", "The first payment"), ("repeating", "Some months"), ("forever", "Every payment")], DefaultValue = "once" },
                            new ConnectorField("months", "How many months, when some", ConnectorFieldKind.Number, ConnectorFieldPlace.None),
                            new ConnectorField("max_redemptions", "How many times it may be used", ConnectorFieldKind.Number, ConnectorFieldPlace.None),
                        ],
                        Run = async (call, ct) =>
                        {
                            string duration = call.Inputs.Text("duration") ?? "once";
                            JsonObject discount = new() { ["name"] = call.Inputs.Require("name"), ["duration"] = duration };
                            if (call.Inputs.Text("percent") is { } percent)
                            {
                                discount["type"] = "percentage";
                                discount["basis_points"] = decimal.TryParse(percent.TrimEnd('%').Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out decimal share) && share is > 0 and <= 100 ? (int)Math.Round(share * 100) : throw new ConnectorException($"'{percent}' is not a percentage: give it as in 10.");
                            }
                            else if (call.Inputs.Text("amount") is { } amount)
                            {
                                string currency = (call.Inputs.Text("currency") ?? "usd").ToLowerInvariant();
                                discount["type"] = "fixed";
                                discount["amount"] = ConnectorMoney.Minor(amount, currency);
                                discount["currency"] = currency;
                            }
                            else
                            {
                                throw new ConnectorException("Give the percentage off, or the amount off.");
                            }

                            if (duration == "repeating")
                                discount["duration_in_months"] = call.Inputs.Number("months") ?? throw new ConnectorException("Say for how many months.");
                            if (call.Inputs.Text("code") is { } code)
                                discount["code"] = code;
                            if (call.Inputs.Number("max_redemptions") is { } most)
                                discount["max_redemptions"] = most;
                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, "discounts/", null, discount, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1);
                        },
                    },
                ]
            ),
        ],
    };

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? detail = reply.Json?["detail"] switch
        {
            JsonArray wrong => string.Join("; ", wrong.Select(w => $"{string.Join('.', (w?["loc"] as JsonArray ?? []).Skip(1).Select(ConnectorJson.Text))}: {ConnectorJson.Text(w?["msg"])}")),
            JsonValue said => ConnectorJson.Text(said),
            _ => null,
        };
        return reply.Status switch
        {
            401 => "Polar refused the token. Make an organization access token again (Settings, Access Tokens), and check the environment (production or sandbox) is the token's own.",
            403 when detail is null => "This Polar token may not do this: give it the scope it needs (Settings, Access Tokens).",
            429 => "Polar takes 500 calls a minute (100 in the sandbox). Try again in a minute.",
            _ => detail is null ? ConnectorJson.StatusMessage("Polar", reply) : $"Polar: {detail}",
        };
    }
}

/// <summary>
/// Gumroad's API v2 (read from Gumroad's own code, 2026-12-02), with a seller's access token (sent as access_token), bodies as forms:
/// products (published or not), sales (listed, read, marked shipped, refunded), subscribers, licenses and offer codes. Gumroad may
/// answer 200 with success: false. Its triggers are resource subscriptions made by API: Gumroad posts a form to the address, which
/// carries the engine's secret in its query, and signs nothing.
/// </summary>
public static class GumroadOperations
{
    public const string TemplateId = "gumroad";

    private static readonly ConnectorField ProductId = new("product_id", "The product", Place: ConnectorFieldPlace.Path) { Required = true, List = "products" };
    private static readonly ConnectorField SaleId = new("sale_id", "The sale: its ID", Place: ConnectorFieldPlace.Path) { Required = true };
    private static readonly ConnectorField LicenseProduct = new("product_id", "The product", Place: ConnectorFieldPlace.Body) { Required = true, List = "products" };
    private static readonly ConnectorField LicenseKey = new("license_key", "The license key") { Required = true };
    private static readonly ConnectorPagination Pages = new("sales", "next_page_key", "page_key", string.Empty, 100);

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "gumroad",
        DisplayName = "Gumroad",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.gumroad.com/v2",
        Auth = ConnectorAuth.InQuery(new Dictionary<string, string> { ["access_token"] = "token" }),
        BodyFormat = ConnectorBodyFormat.Form,
        ConnectionTest = new ConnectorSessionTest("user", answer => $"Connected to Gumroad: {ConnectorJson.Text(answer?["user"]?["name"]) ?? ConnectorJson.Text(answer?["user"]?["email"]) ?? "this account"}."),
        Failure = Failure,
        Lists =
        [
            new ConnectorList { Id = "products", Path = "products", Pagination = new ConnectorPagination("products", "next_page_key", "page_key", string.Empty, 10), ValuePath = "id", Label = item => ConnectorJson.Text(item["name"]) },
        ],
        Resources =
        [
            new ConnectorResource(
                "product",
                "Product",
                [
                    new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the products: their ID, name, price, currency, sales, whether published, and address.", Path = "products", Pagination = new ConnectorPagination("products", "next_page_key", "page_key", string.Empty, 10) },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a product: its name, description, price, variants, sales and address.", Path = "products/{product_id}", Fields = [ProductId], ResultPath = "product" },
                    new ConnectorOperation { Id = "publish", Label = "Publish", Description = "Puts a product on sale.", Method = HttpMethod.Put, Path = "products/{product_id}/enable", Fields = [ProductId], ResultPath = "product" },
                    new ConnectorOperation { Id = "unpublish", Label = "Unpublish", Description = "Takes a product off sale.", Method = HttpMethod.Put, Path = "products/{product_id}/disable", Fields = [ProductId], ResultPath = "product" },
                ]
            ),
            new ConnectorResource(
                "sale",
                "Sale",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the sales, newest first, or those of a product, a buyer's email or a day range: their ID, product, price, buyer, license key and refund.",
                        Path = "sales",
                        Fields =
                        [
                            new ConnectorField("product_id", "Only this product's", Place: ConnectorFieldPlace.Query) { List = "products" },
                            new ConnectorField("email", "Only this buyer's: their email address", Place: ConnectorFieldPlace.Query),
                            new ConnectorField("after", "From this day: 2026-12-01", Place: ConnectorFieldPlace.Query),
                            new ConnectorField("before", "Before this day: 2026-12-31", Place: ConnectorFieldPlace.Query),
                            new ConnectorField("order_id", "Only this order number", ConnectorFieldKind.Number, ConnectorFieldPlace.Query),
                        ],
                        Pagination = Pages,
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a sale: its product, variants, price, buyer, license key, shipping and refund.", Path = "sales/{sale_id}", Fields = [SaleId], ResultPath = "sale" },
                    new ConnectorOperation { Id = "mark_shipped", Label = "Mark shipped", Description = "Marks a physical product's sale as shipped, with its tracking address.", Method = HttpMethod.Put, Path = "sales/{sale_id}/mark_as_shipped", Fields = [SaleId, new ConnectorField("tracking_url", "Its tracking address")], ResultPath = "sale" },
                    new ConnectorOperation
                    {
                        Id = "refund",
                        Label = "Refund",
                        Description = "Refunds a sale, in full or in part.",
                        Fields = [SaleId with { Place = ConnectorFieldPlace.None }, new ConnectorField("amount", "The amount refunded: 10.00; the whole sale when empty", Place: ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            string path = $"sales/{Uri.EscapeDataString(call.Inputs.Require("sale_id"))}";
                            JsonObject body = [];
                            if (call.Inputs.Text("amount") is { } amount)
                            {
                                JsonNode? sale = (await call.Session.SendAsync(HttpMethod.Get, path, null, null, retryAll: true, ct).ConfigureAwait(false))?["sale"];
                                body["amount_cents"] = ConnectorMoney.Minor(amount, ConnectorJson.Text(sale?["currency"]) ?? "usd");
                            }

                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Put, $"{path}/refund", null, body, retryAll: false, ct).ConfigureAwait(false))?["sale"]?.DeepClone(), 1);
                        },
                    },
                ]
            ),
            new ConnectorResource(
                "subscriber",
                "Subscriber",
                [
                    new ConnectorOperation { Id = "list", Label = "List", Description = "Lists a membership's subscribers, or one buyer's: their ID, email, status, recurrence and dates.", Path = "products/{product_id}/subscribers?paginated=true", Fields = [ProductId, new ConnectorField("email", "Only this buyer's: their email address", Place: ConnectorFieldPlace.Query)], Pagination = new ConnectorPagination("subscribers", "next_page_key", "page_key", string.Empty, 100) },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a subscriber: their email, status, recurrence, charges and dates.", Path = "subscribers/{subscriber_id}", Fields = [new ConnectorField("subscriber_id", "The subscriber: their ID", Place: ConnectorFieldPlace.Path) { Required = true }], ResultPath = "subscriber" },
                ]
            ),
            new ConnectorResource(
                "license",
                "License",
                [
                    new ConnectorOperation
                    {
                        Id = "verify",
                        Label = "Verify",
                        Description = "Checks a license key of a product: whether it is good, how many times it was used, and its sale. A use is counted only when asked.",
                        Method = HttpMethod.Post,
                        Path = "licenses/verify",
                        ReadOnly = true,
                        Fields = [LicenseProduct, LicenseKey, new ConnectorField("increment_uses_count", "Count this as a use", ConnectorFieldKind.Boolean) { DefaultValue = false, Label = "Count a use" }],
                        ShapeBody = (call, body) =>
                        {
                            body["increment_uses_count"] = call.Inputs.Flag("increment_uses_count") == true;
                            return body;
                        },
                    },
                    new ConnectorOperation { Id = "enable", Label = "Enable", Description = "Makes a disabled license key good again.", Method = HttpMethod.Put, Path = "licenses/enable", Fields = [LicenseProduct, LicenseKey] },
                    new ConnectorOperation { Id = "disable", Label = "Disable", Description = "Disables a license key: it is no longer good.", Method = HttpMethod.Put, Path = "licenses/disable", Fields = [LicenseProduct, LicenseKey] },
                ]
            ),
            new ConnectorResource(
                "offer_code",
                "Offer code",
                [
                    new ConnectorOperation { Id = "list", Label = "List", Description = "Lists a product's offer codes: their ID, code, amount off, uses and limit.", Path = "products/{product_id}/offer_codes", Fields = [ProductId], ResultPath = "offer_codes" },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Makes an offer code for a product (or all of them): an amount or a percentage off, used a number of times at most.",
                        Fields =
                        [
                            ProductId with { Place = ConnectorFieldPlace.None },
                            new ConnectorField("name", "The code buyers type: WELCOME10", Place: ConnectorFieldPlace.None) { Required = true, Label = "Code" },
                            new ConnectorField("percent", "Its percentage off: 10", Place: ConnectorFieldPlace.None),
                            new ConnectorField("amount", "Or its amount off: 5.00", Place: ConnectorFieldPlace.None),
                            new ConnectorField("max_purchase_count", "How many times it may be used", ConnectorFieldKind.Number, ConnectorFieldPlace.None) { Label = "Most uses" },
                            new ConnectorField("universal", "Good for all the products", ConnectorFieldKind.Boolean, ConnectorFieldPlace.None),
                        ],
                        Run = async (call, ct) =>
                        {
                            string product = call.Inputs.Require("product_id");
                            JsonObject code = new() { ["name"] = call.Inputs.Require("name") };
                            if (call.Inputs.Text("percent") is { } percent)
                            {
                                code["offer_type"] = "percent";
                                code["amount_off"] = decimal.TryParse(percent.TrimEnd('%').Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out decimal share) && share is > 0 and <= 100 ? (int)Math.Round(share) : throw new ConnectorException($"'{percent}' is not a percentage: give it as in 10.");
                            }
                            else if (call.Inputs.Text("amount") is { } amount)
                            {
                                JsonNode? found = (await call.Session.SendAsync(HttpMethod.Get, $"products/{Uri.EscapeDataString(product)}", null, null, retryAll: true, ct).ConfigureAwait(false))?["product"];
                                code["offer_type"] = "cents";
                                code["amount_off"] = ConnectorMoney.Minor(amount, ConnectorJson.Text(found?["currency"]) ?? "usd");
                            }
                            else
                            {
                                throw new ConnectorException("Give the percentage off, or the amount off.");
                            }

                            if (call.Inputs.Number("max_purchase_count") is { } most)
                                code["max_purchase_count"] = most;
                            if (call.Inputs.Flag("universal") == true)
                                code["universal"] = true;
                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, $"products/{Uri.EscapeDataString(product)}/offer_codes", null, code, retryAll: false, ct).ConfigureAwait(false))?["offer_code"]?.DeepClone(), 1);
                        },
                    },
                ]
            ),
        ],
    };

    // Gumroad says most failures in a 200: success false, with its message.
    private static string? Failure(ConnectorReply reply)
    {
        bool refused = reply.Json?["success"] is JsonValue success && success.TryGetValue(out bool ok) && !ok;
        if (reply.Status is >= 200 and < 300 && !refused)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["message"]) ?? ConnectorJson.Text(reply.Json?["error"]);
        return reply.Status switch
        {
            401 => "Gumroad refused the access token. Make one again (Settings, Advanced, Applications: Generate access token).",
            403 => "This Gumroad token may not do this: make it again with the scope it needs.",
            _ => said is null ? ConnectorJson.StatusMessage("Gumroad", reply) : $"Gumroad: {said}",
        };
    }
}

/// <summary>Amounts as people write them (49.90), in a currency's smallest unit as the services count them (4990).</summary>
public static class ConnectorMoney
{
    // ISO 4217 currencies without decimals.
    private static readonly HashSet<string> Whole = new(StringComparer.OrdinalIgnoreCase) { "JPY", "KRW", "VND", "CLP", "ISK", "HUF", "TWD", "UGX", "XAF", "XOF", "XPF", "BIF", "DJF", "GNF", "KMF", "MGA", "PYG", "RWF", "VUV" };

    public static long Minor(string amount, string currency)
    {
        string written = amount.Trim().Replace(" ", string.Empty, StringComparison.Ordinal).Replace(',', '.');
        if (!decimal.TryParse(written, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal value) || value <= 0)
            throw new ConnectorException($"'{amount}' is not an amount: give it as in 49.90.");
        return (long)Math.Round(Whole.Contains(currency) ? value : value * 100, MidpointRounding.AwayFromZero);
    }

    /// <summary>An amount the service counts in the smallest unit (4990, as a number or a text), as people write it: 49.90; null when it is none.</summary>
    public static string? Major(JsonNode? minor, string? currency)
    {
        if (!decimal.TryParse(ConnectorJson.Text(minor), NumberStyles.Number, CultureInfo.InvariantCulture, out decimal value))
            return null;
        return currency is not null && Whole.Contains(currency) ? value.ToString("0", CultureInfo.InvariantCulture) : (value / 100).ToString("0.00", CultureInfo.InvariantCulture);
    }
}

/// <summary>Paddle's API, shared by its step and its agent tool.</summary>
public sealed class PaddleService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(PaddleOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

/// <summary>Polar's API, shared by its step and its agent tool.</summary>
public sealed class PolarService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(PolarOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

/// <summary>Gumroad's API, shared by its step and its agent tool.</summary>
public sealed class GumroadService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(GumroadOperations.Definition, credentialsService, httpClientFactory, logger, configuration);
