using System.Globalization;
using System.Text.Json.Nodes;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>
/// Mollie's API v2 (read 2026-11-19), with a website profile's API key (live_… or test_…), or an organization access token (access_…)
/// with the profile it works for: payments and their checkout links, payment links, refunds and customers. An amount is written as
/// text with its cents ("10.00") and its currency. Mollie's webhooks are made by the API with an organization access token only.
/// </summary>
public static class MollieOperations
{
    public const string TemplateId = "mollie";
    internal const string ProfileField = "profile_id";
    internal const string TestField = "test_mode";

    private static readonly ConnectorField Amount = new("amount", "The amount, with its cents: 49.90", Place: ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField Currency = new("currency", "Its currency, in three letters", Place: ConnectorFieldPlace.None) { DefaultValue = "EUR", Placeholder = "EUR" };
    private static readonly ConnectorField Description = new("description", "What it is for, as the customer sees it", Place: ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField PaymentId = new("payment_id", "The payment: its ID (tr_…)", Place: ConnectorFieldPlace.None) { Required = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "mollie",
        DisplayName = "Mollie",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.mollie.com/v2",
        SessionFields = [ProfileField, TestField],
        ConnectionTest = new ConnectorSessionTest("methods", answer => $"Connected to Mollie: {(answer?["_embedded"]?["methods"] as JsonArray)?.Count ?? 0} payment method(s) on."),
        Failure = Failure,
        Resources =
        [
            new ConnectorResource(
                "payment",
                "Payment",
                [
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Makes a payment and gives its checkout address, where the customer pays. It is paid only once they did.",
                        Fields = [Amount, Currency, Description, new ConnectorField("redirect_url", "Where the customer goes after paying: your page", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("metadata", "Values of your own, kept with it: {\"order_id\": \"1001\"}", ConnectorFieldKind.Json, ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            JsonObject payment = new() { ["amount"] = Money(call), ["description"] = call.Inputs.Require("description"), ["redirectUrl"] = call.Inputs.Require("redirect_url") };
                            if (call.Inputs.Json("metadata") is JsonObject metadata)
                                payment["metadata"] = metadata;
                            JsonNode? made = await call.Session.SendAsync(HttpMethod.Post, "payments", null, Scoped(call.Session, payment), retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(Summary(made, "checkout"), 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the payments, newest first: their ID, amount, status (open, paid, failed, expired…), description and method.",
                        Pagination = new ConnectorPagination("_embedded.payments", string.Empty, "from", "limit", 250),
                        ReadOnly = true,
                        Run = (call, ct) => ListAsync(call, "payments", "payments", ct),
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a payment: its amount, status, method, customer and when it was paid.", Fields = [PaymentId], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, $"payments/{Id(call, "payment_id")}", Scope(call.Session), null, retryAll: true, ct).ConfigureAwait(false))?.DeepClone(), 1) },
                    new ConnectorOperation
                    {
                        Id = "refund",
                        Label = "Refund",
                        Description = "Gives a paid payment's money back, in full or in part. It cannot be taken back once Mollie sent it.",
                        Fields = [PaymentId, Amount with { Description = "How much to give back, with its cents: 49.90" }, Currency, new ConnectorField("refund_description", "Why, as the customer sees it", Place: ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            JsonObject refund = new() { ["amount"] = Money(call) };
                            if (call.Inputs.Text("refund_description") is { } why)
                                refund["description"] = why;
                            JsonNode? made = await call.Session.SendAsync(HttpMethod.Post, $"payments/{Id(call, "payment_id")}/refunds", null, Scoped(call.Session, refund), retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(made?.DeepClone(), 1);
                        },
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
                        Description = "Makes a payment link to send to a customer by email or chat: of a fixed amount, or one they type.",
                        Fields = [Amount with { Required = false, Description = "The amount, with its cents: 49.90 (empty: the customer types it)" }, Currency, Description, new ConnectorField("expires_at", "When it stops working: 2026-12-31T23:59:59+01:00", Place: ConnectorFieldPlace.None), new ConnectorField("reusable", "Can be paid more than once", ConnectorFieldKind.Boolean, ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            JsonObject link = new() { ["description"] = call.Inputs.Require("description") };
                            if (call.Inputs.Text("amount") is not null)
                                link["amount"] = Money(call);
                            if (call.Inputs.Text("expires_at") is { } expires)
                                link["expiresAt"] = expires;
                            if (call.Inputs.Flag("reusable") == true)
                                link["reusable"] = true;
                            JsonNode? made = await call.Session.SendAsync(HttpMethod.Post, "payment-links", null, Scoped(call.Session, link), retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(Summary(made, "paymentLink"), 1);
                        },
                    },
                ]
            ),
            new ConnectorResource(
                "customer",
                "Customer",
                [
                    new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the customers: their ID, name and email address.", Pagination = new ConnectorPagination("_embedded.customers", string.Empty, "from", "limit", 250), ReadOnly = true, Run = (call, ct) => ListAsync(call, "customers", "customers", ct) },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Adds a customer, for their payments and later ones.",
                        Fields = [new ConnectorField("name", "Their name", Place: ConnectorFieldPlace.None), new ConnectorField("email", "Their email address", Place: ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            JsonObject customer = [];
                            foreach (string name in new[] { "name", "email" })
                            {
                                if (call.Inputs.Text(name) is { } value)
                                    customer[name] = value;
                            }

                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, "customers", null, Scoped(call.Session, customer), retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1);
                        },
                    },
                ]
            ),
        ],
    };

    private static string Id(ConnectorCall call, string name) => Uri.EscapeDataString(call.Inputs.Require(name));

    /// <summary>An organization access token works for a profile, and in test mode only when said: an API key is its profile's, in its mode.</summary>
    internal static bool Organization(ConnectorSession session) => session.Token.StartsWith("access_", StringComparison.Ordinal);

    internal static JsonObject Scoped(ConnectorSession session, JsonObject body)
    {
        if (!Organization(session))
            return body;
        body["profileId"] = session.FieldOrNull(ProfileField) ?? throw new ConnectorException("An organization access token works for a profile: give its ID (pfl_…) on the Mollie connection.");
        if (IsTest(session))
            body["testmode"] = true;
        return body;
    }

    private static Dictionary<string, string>? Scope(ConnectorSession session) =>
        Organization(session) ? new Dictionary<string, string>(IsTest(session) ? [new("testmode", "true")] : []) { ["profileId"] = session.FieldOrNull(ProfileField) ?? string.Empty } : null;

    private static bool IsTest(ConnectorSession session) => session.FieldOrNull(TestField) is { } test && (test.Equals("true", StringComparison.OrdinalIgnoreCase) || test == "1" || test.Equals("yes", StringComparison.OrdinalIgnoreCase));

    private static JsonObject Money(ConnectorCall call)
    {
        string amount = call.Inputs.Require("amount").Replace(',', '.');
        return decimal.TryParse(amount, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal value) && value > 0
            ? new JsonObject { ["currency"] = (call.Inputs.Text("currency") ?? "EUR").ToUpperInvariant(), ["value"] = value.ToString("0.00", CultureInfo.InvariantCulture) }
            : throw new ConnectorException($"'{amount}' is not an amount: write it as 49.90.");
    }

    // What a person needs from what was made: its ID, its status, and the address to send the customer to.
    private static JsonNode? Summary(JsonNode? made, string link)
    {
        if (made is not JsonObject answer)
            return made;
        JsonObject result = (JsonObject)answer.DeepClone();
        result["url"] = ConnectorJson.Text(answer["_links"]?[link]?["href"]);
        return result;
    }

    private static async Task<ConnectorOutcome> ListAsync(ConnectorCall call, string path, string items, CancellationToken ct)
    {
        int wanted = call.Inputs.All ? 10_000 : Math.Max(call.Inputs.Limit, 1);
        JsonArray found = [];
        string? from = null;
        bool more;
        do
        {
            Dictionary<string, string> query = Scope(call.Session) ?? [];
            query["limit"] = Math.Min(250, wanted - found.Count).ToString(CultureInfo.InvariantCulture);
            if (from is not null)
                query["from"] = from;
            JsonNode? page = await call.Session.SendAsync(HttpMethod.Get, path, query, null, retryAll: true, ct).ConfigureAwait(false);
            foreach (JsonNode? item in page?["_embedded"]?[items] as JsonArray ?? [])
                found.Add(item?.DeepClone());
            string? next = ConnectorJson.Text(page?["_links"]?["next"]?["href"]);
            more = next is not null;
            from = next is null ? null : System.Web.HttpUtility.ParseQueryString(new Uri(next).Query)["from"];
        }
        while (more && from is not null && found.Count < wanted);

        return new ConnectorOutcome(found, found.Count, HasMore: more);
    }

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["detail"]);
        string? field = ConnectorJson.Text(reply.Json?["field"]);
        return reply.Status switch
        {
            401 => "Mollie refused the key. Copy it again from Mollie: Developers, API keys (live_… or test_…).",
            403 => $"Mollie does not allow this to this key{(said is null ? "" : $": {said}")}.",
            404 => "Mollie cannot find this payment or customer. Check its ID, and that it is in the same mode (live or test) as the key.",
            409 => "Mollie already has the same refund on its way.",
            _ => said is null ? ConnectorJson.StatusMessage("Mollie", reply) : $"Mollie: {said}{(field is null ? "" : $" ({field})")}",
        };
    }
}

/// <summary>
/// PayPal's REST APIs (read 2026-11-19), in its sandbox or live, with an app's client ID and secret: PayPal gives a token for them
/// that lasts some hours, asked again when it ends. Orders (paid by the buyer at their approval address, then captured), invoices,
/// refunds of a capture, and the transactions of the account. An amount is written as text with its cents ("10.50").
/// </summary>
public static class PayPalOperations
{
    public const string TemplateId = "paypal";

    private static readonly ConnectorField Amount = new("amount", "The amount, with its cents: 49.90", Place: ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField Currency = new("currency", "Its currency, in three letters", Place: ConnectorFieldPlace.None) { DefaultValue = "EUR", Placeholder = "EUR" };
    private static readonly ConnectorField OrderId = new("order_id", "The order: its ID", Place: ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField InvoiceId = new("invoice_id", "The invoice: its ID (INV2-…)", Place: ConnectorFieldPlace.None) { Required = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "paypal",
        DisplayName = "PayPal",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api-m.paypal.com",
        Region = new ConnectorRegion("environment", [("live", "https://api-m.paypal.com"), ("sandbox", "https://api-m.sandbox.paypal.com")]),
        TokenIssuer = new ConnectorTokenIssuer(["client_id", "client_secret"], IssueAsync),
        ConnectionTest = new ConnectorSessionTest("v1/notifications/webhooks-event-types", _ => "Connected to PayPal: the app's client ID and secret give a token."),
        Failure = Failure,
        Resources =
        [
            new ConnectorResource(
                "order",
                "Order",
                [
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Makes an order and gives its approval address, where the buyer pays with PayPal. Capture it once they approved it.",
                        Fields =
                        [
                            Amount,
                            Currency,
                            new ConnectorField("description", "What it is for, as the buyer sees it", Place: ConnectorFieldPlace.None),
                            new ConnectorField("return_url", "Where the buyer goes once they approved it", Place: ConnectorFieldPlace.None),
                            new ConnectorField("cancel_url", "Where the buyer goes when they cancel", Place: ConnectorFieldPlace.None),
                            new ConnectorField("reference", "Your own reference for it: an order number", Place: ConnectorFieldPlace.None),
                        ],
                        Run = async (call, ct) =>
                        {
                            JsonObject unit = new() { ["amount"] = Money(call) };
                            if (call.Inputs.Text("description") is { } description)
                                unit["description"] = description;
                            if (call.Inputs.Text("reference") is { } reference)
                                unit["custom_id"] = reference;
                            JsonObject order = new() { ["intent"] = "CAPTURE", ["purchase_units"] = new JsonArray(unit) };
                            if (call.Inputs.Text("return_url") is { } back)
                            {
                                JsonObject context = new() { ["return_url"] = back, ["user_action"] = "PAY_NOW" };
                                if (call.Inputs.Text("cancel_url") is { } cancel)
                                    context["cancel_url"] = cancel;
                                order["payment_source"] = new JsonObject { ["paypal"] = new JsonObject { ["experience_context"] = context } };
                            }

                            JsonNode? made = await call.Session.SendAsync(HttpMethod.Post, "v2/checkout/orders", null, order, retryAll: false, ct).ConfigureAwait(false);
                            JsonObject result = made?.DeepClone() as JsonObject ?? [];
                            result["approve_url"] = (made?["links"] as JsonArray)?.FirstOrDefault(l => ConnectorJson.Text(l?["rel"]) is "approve" or "payer-action")?["href"]?.DeepClone();
                            return new ConnectorOutcome(result, 1);
                        },
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads an order: its status (CREATED, APPROVED, COMPLETED…), amount, buyer and captures.", Fields = [OrderId], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, $"v2/checkout/orders/{Id(call, "order_id")}", null, null, retryAll: true, ct).ConfigureAwait(false))?.DeepClone(), 1) },
                    new ConnectorOperation
                    {
                        Id = "capture",
                        Label = "Capture",
                        Description = "Takes the payment of an order the buyer approved. It gives the capture's ID, which a refund needs.",
                        Fields = [OrderId],
                        Run = async (call, ct) =>
                        {
                            JsonNode? done = await call.Session.SendAsync(HttpMethod.Post, $"v2/checkout/orders/{Id(call, "order_id")}/capture", null, [], retryAll: false, ct).ConfigureAwait(false);
                            JsonObject result = done?.DeepClone() as JsonObject ?? [];
                            result["capture_id"] = ConnectorJson.Text(done?["purchase_units"]?[0]?["payments"]?["captures"]?[0]?["id"]);
                            return new ConnectorOutcome(result, 1);
                        },
                    },
                ]
            ),
            new ConnectorResource(
                "payment",
                "Payment",
                [
                    new ConnectorOperation
                    {
                        Id = "refund",
                        Label = "Refund",
                        Description = "Gives a captured payment's money back: all of it, or the amount given. It cannot be taken back.",
                        Fields = [new ConnectorField("capture_id", "The capture: its ID", Place: ConnectorFieldPlace.None) { Required = true }, Amount with { Required = false, Description = "How much to give back, with its cents (empty: all of it)" }, Currency, new ConnectorField("note", "Why, as the buyer sees it", Place: ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            JsonObject refund = [];
                            if (call.Inputs.Text("amount") is not null)
                                refund["amount"] = Money(call);
                            if (call.Inputs.Text("note") is { } note)
                                refund["note_to_payer"] = note;
                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, $"v2/payments/captures/{Id(call, "capture_id")}/refund", null, refund, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "search",
                        Label = "List transactions",
                        Description = "Lists the account's transactions between two days, 31 days at most: payments, refunds, fees. PayPal shows them up to 3 hours late.",
                        Fields = [new ConnectorField("start_date", "From: 2026-11-01", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("end_date", "To: 2026-11-19", Place: ConnectorFieldPlace.None) { Required = true }],
                        Pagination = new ConnectorPagination("transaction_details", string.Empty, "page", "page_size", 500) { PageNumber = true },
                        ReadOnly = true,
                        Run = (call, ct) =>
                        {
                            Dictionary<string, string> query = new() { ["start_date"] = Day(call.Inputs.Require("start_date"), start: true), ["end_date"] = Day(call.Inputs.Require("end_date"), start: false), ["fields"] = "all" };
                            return call.Session.PaginateAsync(HttpMethod.Get, "v1/reporting/transactions", query, null, new ConnectorPagination("transaction_details", string.Empty, "page", "page_size", 500) { PageNumber = true }, call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1), retryAll: true, ct);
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
                        Id = "create",
                        Label = "Create",
                        Description = "Makes a draft invoice for a customer, one line per item. Send it to have it reach them.",
                        Fields =
                        [
                            new ConnectorField("recipient_email", "The customer's email address", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("items", "Its lines: [{\"name\": \"Consulting\", \"quantity\": 2, \"price\": \"400.00\"}]", ConnectorFieldKind.Json, ConnectorFieldPlace.None) { Required = true },
                            Currency,
                            new ConnectorField("note", "A note to the customer", Place: ConnectorFieldPlace.None),
                            new ConnectorField("due_date", "When it is due: 2026-12-19", Place: ConnectorFieldPlace.None),
                        ],
                        Run = async (call, ct) =>
                        {
                            string currency = (call.Inputs.Text("currency") ?? "EUR").ToUpperInvariant();
                            JsonArray items = [];
                            foreach (JsonObject line in (call.Inputs.Json("items") as JsonArray ?? throw new ConnectorException("Give the invoice's lines as a list.")).OfType<JsonObject>())
                            {
                                string price = ConnectorJson.Text(line["price"]) ?? throw new ConnectorException("Each line needs a price: \"400.00\".");
                                items.Add(new JsonObject { ["name"] = ConnectorJson.Text(line["name"]) ?? "Item", ["quantity"] = ConnectorJson.Text(line["quantity"]) ?? "1", ["unit_amount"] = new JsonObject { ["currency_code"] = currency, ["value"] = price } });
                            }

                            JsonObject detail = new() { ["currency_code"] = currency };
                            if (call.Inputs.Text("note") is { } note)
                                detail["note"] = note;
                            if (call.Inputs.Text("due_date") is { } due)
                                detail["payment_term"] = new JsonObject { ["term_type"] = "DUE_ON_DATE_SPECIFIED", ["due_date"] = due };
                            JsonObject invoice = new() { ["detail"] = detail, ["primary_recipients"] = new JsonArray(new JsonObject { ["billing_info"] = new JsonObject { ["email_address"] = call.Inputs.Require("recipient_email") } }), ["items"] = items };
                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, "v2/invoicing/invoices", null, invoice, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "send",
                        Label = "Send",
                        Description = "Sends a draft invoice to its customer by email, with its address to pay it.",
                        Fields = [InvoiceId],
                        Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, $"v2/invoicing/invoices/{Id(call, "invoice_id")}/send", null, new JsonObject { ["send_to_recipient"] = true }, retryAll: false, ct).ConfigureAwait(false))?.DeepClone() ?? new JsonObject { ["sent"] = true }, 1),
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads an invoice: its status (DRAFT, SENT, PAID…), lines, amounts and customer.", Fields = [InvoiceId], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, $"v2/invoicing/invoices/{Id(call, "invoice_id")}", null, null, retryAll: true, ct).ConfigureAwait(false))?.DeepClone(), 1) },
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the invoices: their ID, number, status, customer and amount.",
                        Pagination = new ConnectorPagination("items", string.Empty, "page", "page_size", 100) { PageNumber = true },
                        ReadOnly = true,
                        Run = (call, ct) => call.Session.PaginateAsync(HttpMethod.Get, "v2/invoicing/invoices", [], null, new ConnectorPagination("items", string.Empty, "page", "page_size", 100) { PageNumber = true }, call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1), retryAll: true, ct),
                    },
                ]
            ),
        ],
    };

    private static string Id(ConnectorCall call, string name) => Uri.EscapeDataString(call.Inputs.Require(name));

    private static JsonObject Money(ConnectorCall call)
    {
        string amount = call.Inputs.Require("amount").Replace(',', '.');
        return decimal.TryParse(amount, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal value) && value > 0
            ? new JsonObject { ["currency_code"] = (call.Inputs.Text("currency") ?? "EUR").ToUpperInvariant(), ["value"] = value.ToString("0.00", CultureInfo.InvariantCulture) }
            : throw new ConnectorException($"'{amount}' is not an amount: write it as 49.90.");
    }

    private static string Day(string given, bool start) =>
        DateTimeOffset.TryParse(given, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset day)
            ? (given.Contains('T', StringComparison.Ordinal) ? day : start ? day : day.AddDays(1).AddSeconds(-1)).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)
            : throw new ConnectorException($"'{given}' is not a day: 2026-11-19.");

    // The client credentials grant: a token for some hours, asked with the app's ID and secret.
    private static async Task<ConnectorIssuedToken> IssueAsync(ConnectorTokenRequest request, CancellationToken ct)
    {
        if (!request.Fields.TryGetValue("client_id", out string? clientId) || !request.Fields.TryGetValue("client_secret", out string? secret))
            throw new ConnectorException("The PayPal connection needs the app's client ID and secret.");
        using HttpRequestMessage ask = new(HttpMethod.Post, request.BaseUrl.TrimEnd('/') + "/v1/oauth2/token") { Content = new FormUrlEncodedContent([new("grant_type", "client_credentials")]) };
        ask.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Basic", Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{clientId}:{secret}")));
        using HttpResponseMessage response = await request.Http.SendAsync(ask, ct).ConfigureAwait(false);
        string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        JsonNode? answer = null;
        try
        {
            answer = text.Length > 0 ? JsonNode.Parse(text) : null;
        }
        catch (System.Text.Json.JsonException)
        {
            // A page, not an answer: said below by its status.
        }

        if (!response.IsSuccessStatusCode || ConnectorJson.Text(answer?["access_token"]) is not { } token)
            throw new ConnectorException($"PayPal did not give a token for this app{(ConnectorJson.Text(answer?["error_description"]) is { } said ? $": {said}" : "")}. Check the client ID and secret, and that they are of the environment given (live or sandbox).", (int)response.StatusCode);
        int seconds = answer?["expires_in"] is JsonValue lasts && lasts.TryGetValue(out int s) ? s : 3_600;
        return new ConnectorIssuedToken(token, DateTimeOffset.UtcNow.AddSeconds(seconds));
    }

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["details"]?[0]?["description"]) ?? ConnectorJson.Text(reply.Json?["message"]);
        string? issue = ConnectorJson.Text(reply.Json?["details"]?[0]?["issue"]) ?? ConnectorJson.Text(reply.Json?["name"]);
        return reply.Status switch
        {
            401 => "PayPal refused the app's token. Check the client ID and secret, and the environment (live or sandbox).",
            403 => $"PayPal does not allow this to this app{(said is null ? "" : $": {said}")}. Turn on what it needs in the app's settings (Invoicing, Transaction search).",
            404 => "PayPal cannot find this order, capture or invoice. Check its ID, and the environment (live or sandbox).",
            _ => said is null ? ConnectorJson.StatusMessage("PayPal", reply) : $"PayPal: {said}{(issue is null ? "" : $" ({issue})")}",
        };
    }
}

/// <summary>Mollie's API, shared by its step and its agent tool.</summary>
public sealed class MollieService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(MollieOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

/// <summary>PayPal's API, shared by its step and its agent tool.</summary>
public sealed class PayPalService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(PayPalOperations.Definition, credentialsService, httpClientFactory, logger, configuration);
