using System.Globalization;
using System.Text.Json.Nodes;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>
/// Pennylane's API v2 (read 2026-11-19), with a company's API token: customer invoices (drafted, finalized, marked paid), customers,
/// supplier invoices, products and bank transactions. An amount is written as text ("33.33"), before tax on an invoice's line, and a
/// French VAT rate by its code (FR_200 for 20 %). Lists page by a cursor, 100 at most a page.
/// </summary>
public static class PennylaneOperations
{
    public const string TemplateId = "pennylane";

    private static readonly ConnectorPagination Pages = new("items", "next_cursor", "cursor", "limit", 100) { HasMorePath = "has_more" };

    private static readonly ConnectorField InvoiceId = new("invoice_id", "The invoice: its Pennylane ID", Place: ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField Filter = new("filter", "Pennylane's filter, as JSON: [{\"field\": \"date\", \"operator\": \"gteq\", \"value\": \"2026-11-01\"}]", ConnectorFieldKind.Json, ConnectorFieldPlace.None);
    private static readonly ConnectorField Address = new("address", "The street address", Place: ConnectorFieldPlace.None);
    private static readonly ConnectorField PostalCode = new("postal_code", "The postal code", Place: ConnectorFieldPlace.None);
    private static readonly ConnectorField City = new("city", "The city", Place: ConnectorFieldPlace.None);
    private static readonly ConnectorField Country = new("country", "The country, in two letters", Place: ConnectorFieldPlace.None) { DefaultValue = "FR", Placeholder = "FR" };
    private static readonly ConnectorField Emails = new("emails", "Email addresses the invoices go to, separated by commas", Place: ConnectorFieldPlace.None);

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "pennylane",
        DisplayName = "Pennylane",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://app.pennylane.com/api/external/v2",
        ConnectionTest = new ConnectorSessionTest("me", answer => $"Connected to Pennylane: {ConnectorJson.Text(answer?["company"]?["name"]) ?? "this company"}."),
        Failure = Failure,
        Resources =
        [
            new ConnectorResource(
                "customer_invoice",
                "Customer invoice",
                [
                    new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the customer invoices, newest first: their number, customer, amounts, status (draft, upcoming, late, paid…) and PDF address.", Fields = [Filter], Pagination = Pages, ReadOnly = true, Run = (call, ct) => PageAsync(call, "customer_invoices", ct) },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a customer invoice: its lines, amounts, status, what remains to be paid, and its PDF address (for 30 minutes).", Fields = [InvoiceId], ReadOnly = true, Run = (call, ct) => SendAsync(call, HttpMethod.Get, $"customer_invoices/{Id(call, "invoice_id")}", null, ct) },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create draft",
                        Description = "Drafts an invoice for a customer, one line per item, prices before tax. Finalize it to give it its number and send it.",
                        Fields =
                        [
                            new ConnectorField("customer_id", "The customer: their Pennylane ID", ConnectorFieldKind.Number, ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("date", "Its date: 2026-11-19 (today when empty)", Place: ConnectorFieldPlace.None),
                            new ConnectorField("deadline", "When it is due: 2026-12-19 (in 30 days when empty)", Place: ConnectorFieldPlace.None),
                            new ConnectorField("lines", "Its lines: [{\"label\": \"Consulting\", \"quantity\": 2, \"unit_price\": \"400.00\", \"vat_rate\": \"FR_200\", \"unit\": \"day\"}], or [{\"product_id\": 12, \"quantity\": 1}]", ConnectorFieldKind.Json, ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("label", "A title for it", Place: ConnectorFieldPlace.None),
                        ],
                        Run = (call, ct) =>
                        {
                            DateTime today = DateTime.UtcNow.Date;
                            JsonArray lines = [];
                            foreach (JsonObject line in (call.Inputs.Json("lines") as JsonArray ?? throw new ConnectorException("Give the invoice's lines as a list.")).OfType<JsonObject>())
                            {
                                if (line["product_id"] is { } product)
                                {
                                    lines.Add(new JsonObject { ["product_id"] = product.DeepClone(), ["quantity"] = line["quantity"]?.DeepClone() ?? 1 });
                                    continue;
                                }

                                lines.Add(new JsonObject
                                {
                                    ["label"] = ConnectorJson.Text(line["label"]) ?? throw new ConnectorException("Each line needs a label, or a product_id."),
                                    ["quantity"] = line["quantity"]?.DeepClone() ?? 1,
                                    ["raw_currency_unit_price"] = ConnectorJson.Text(line["unit_price"]) ?? throw new ConnectorException("Each line needs its unit price before tax: \"400.00\"."),
                                    ["unit"] = ConnectorJson.Text(line["unit"]) ?? "piece",
                                    ["vat_rate"] = ConnectorJson.Text(line["vat_rate"]) ?? "FR_200",
                                });
                            }

                            JsonObject invoice = new()
                            {
                                ["customer_id"] = call.Inputs.Number("customer_id") ?? throw new ConnectorException("Give the customer's Pennylane ID."),
                                ["date"] = call.Inputs.Text("date") ?? today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                                ["deadline"] = call.Inputs.Text("deadline") ?? today.AddDays(30).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                                ["draft"] = true,
                                ["invoice_lines"] = lines,
                            };
                            if (call.Inputs.Text("label") is { } label)
                                invoice["label"] = label;
                            return SendAsync(call, HttpMethod.Post, "customer_invoices", invoice, ct);
                        },
                    },
                    new ConnectorOperation { Id = "finalize", Label = "Finalize", Description = "Finalizes a draft invoice: it gets its number and can no longer be changed.", Fields = [InvoiceId], Run = (call, ct) => SendAsync(call, HttpMethod.Put, $"customer_invoices/{Id(call, "invoice_id")}/finalize", [], ct) },
                    new ConnectorOperation { Id = "mark_paid", Label = "Mark as paid", Description = "Marks a finalized invoice as paid, for a payment Pennylane did not see.", Fields = [InvoiceId], Run = (call, ct) => SendAsync(call, HttpMethod.Put, $"customer_invoices/{Id(call, "invoice_id")}/mark_as_paid", [], ct) },
                ]
            ),
            new ConnectorResource(
                "customer",
                "Customer",
                [
                    new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the customers, companies and people: their ID, name, emails and address.", Fields = [Filter], Pagination = Pages, ReadOnly = true, Run = (call, ct) => PageAsync(call, "customers", ct) },
                    new ConnectorOperation
                    {
                        Id = "create_company",
                        Label = "Create company",
                        Description = "Adds a company as a customer, with its billing address.",
                        Fields = [new ConnectorField("name", "Its name", Place: ConnectorFieldPlace.None) { Required = true }, Address, PostalCode, City, Country, Emails, new ConnectorField("reg_no", "Its SIREN or registration number", Place: ConnectorFieldPlace.None), new ConnectorField("vat_number", "Its VAT number", Place: ConnectorFieldPlace.None)],
                        Run = (call, ct) =>
                        {
                            JsonObject customer = Customer(call);
                            customer["name"] = call.Inputs.Require("name");
                            foreach (string name in new[] { "reg_no", "vat_number" })
                            {
                                if (call.Inputs.Text(name) is { } value)
                                    customer[name] = value;
                            }

                            return SendAsync(call, HttpMethod.Post, "company_customers", customer, ct);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "create_individual",
                        Label = "Create person",
                        Description = "Adds a person as a customer, with their billing address.",
                        Fields = [new ConnectorField("first_name", "Their first name", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("last_name", "Their last name", Place: ConnectorFieldPlace.None) { Required = true }, Address, PostalCode, City, Country, Emails],
                        Run = (call, ct) =>
                        {
                            JsonObject customer = Customer(call);
                            customer["first_name"] = call.Inputs.Require("first_name");
                            customer["last_name"] = call.Inputs.Require("last_name");
                            return SendAsync(call, HttpMethod.Post, "individual_customers", customer, ct);
                        },
                    },
                ]
            ),
            new ConnectorResource("supplier_invoice", "Supplier invoice", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the supplier invoices, newest first: the supplier, amounts, date and whether they are paid.", Fields = [Filter], Pagination = Pages, ReadOnly = true, Run = (call, ct) => PageAsync(call, "supplier_invoices", ct) }]),
            new ConnectorResource("product", "Product", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the products: their ID, label, price before tax, VAT rate and unit, for an invoice's lines.", Pagination = Pages, ReadOnly = true, Run = (call, ct) => PageAsync(call, "products", ct) }]),
            new ConnectorResource("transaction", "Bank transaction", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the bank transactions Pennylane received from the company's banks: their date, label and amount.", Fields = [Filter], Pagination = Pages, ReadOnly = true, Run = (call, ct) => PageAsync(call, "transactions", ct) }]),
        ],
    };

    private static string Id(ConnectorCall call, string name) => Uri.EscapeDataString(call.Inputs.Require(name));

    private static JsonObject Customer(ConnectorCall call)
    {
        JsonObject customer = [];
        if (call.Inputs.Text("address") is { } street)
        {
            customer["billing_address"] = new JsonObject
            {
                ["address"] = street,
                ["postal_code"] = call.Inputs.Text("postal_code") ?? string.Empty,
                ["city"] = call.Inputs.Text("city") ?? string.Empty,
                ["country_alpha2"] = (call.Inputs.Text("country") ?? "FR").ToUpperInvariant(),
            };
        }

        if (call.Inputs.Text("emails") is { } emails)
            customer["emails"] = EmailConnectors.List(emails);
        return customer;
    }

    private static Task<ConnectorOutcome> PageAsync(ConnectorCall call, string path, CancellationToken ct)
    {
        Dictionary<string, string> query = [];
        if (call.Inputs.Json("filter") is JsonArray filter)
            query["filter"] = filter.ToJsonString();
        return call.Session.PaginateAsync(HttpMethod.Get, path, query, null, Pages, call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1), retryAll: true, ct);
    }

    private static async Task<ConnectorOutcome> SendAsync(ConnectorCall call, HttpMethod method, string path, JsonObject? body, CancellationToken ct) =>
        new((await call.Session.SendAsync(method, path, null, body, retryAll: method == HttpMethod.Get, ct).ConfigureAwait(false))?.DeepClone() ?? new JsonObject { ["done"] = true }, 1);

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["error"]) ?? ConnectorJson.Text(reply.Json?["message"]);
        return reply.Status switch
        {
            401 => "Pennylane refused the token: it is wrong or expired. Make a new one in Pennylane: Settings, Connectivity, Developers.",
            403 => $"Pennylane does not allow this to this token{(said is null ? "" : $": {said}")}. A token made Read only cannot change anything.",
            404 => "Pennylane cannot find this invoice or customer. Check its ID.",
            _ => said is null ? ConnectorJson.StatusMessage("Pennylane", reply) : $"Pennylane: {said}",
        };
    }
}

/// <summary>
/// Qonto's Business API (read 2026-11-19), with the organization's login and secret key: its bank accounts and balances, their
/// transactions, receipts attached to them, labels and members. Read only, but for a receipt: transfers ask a strong authentication
/// Qonto gives only to a person, and are left to Qonto.
/// </summary>
public static class QontoOperations
{
    public const string TemplateId = "qonto";
    internal const string Accounts = "accounts";

    private static readonly ConnectorField Account = new("bank_account_id", "The bank account", Place: ConnectorFieldPlace.None) { Required = true, List = Accounts };
    private static readonly ConnectorField TransactionId = new("transaction_id", "The transaction: its ID (a UUID)", Place: ConnectorFieldPlace.None) { Required = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "qonto",
        DisplayName = "Qonto",
        CredentialsTemplateId = TemplateId,
        TokenField = "secret_key",
        BaseUrl = "https://thirdparty.qonto.com",
        Auth = ConnectorAuth.Pair("Authorization", "login"),
        ConnectionTest = new ConnectorSessionTest("v2/organization", answer => $"Connected to Qonto: {ConnectorJson.Text(answer?["organization"]?["name"]) ?? ConnectorJson.Text(answer?["organization"]?["legal_name"]) ?? "this organization"}."),
        Failure = Failure,
        Lists = [new ConnectorList { Id = Accounts, Path = "v2/organization", Pagination = new ConnectorPagination("organization.bank_accounts", string.Empty, string.Empty, string.Empty, ConnectorListResult.MaxItems), ValuePath = "id", Label = item => $"{ConnectorJson.Text(item["name"])} ({ConnectorJson.Text(item["iban"])})" }],
        Resources =
        [
            new ConnectorResource("account", "Bank account", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the organization's bank accounts: their name, IBAN, balance and the balance that can be spent.", ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, "v2/organization", null, null, retryAll: true, ct).ConfigureAwait(false))?["organization"]?["bank_accounts"]?.DeepClone(), 1) }]),
            new ConnectorResource(
                "transaction",
                "Transaction",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists an account's transactions, the latest settled first: their label, amount, side (credit or debit), date, category and whether a receipt is attached.",
                        Fields =
                        [
                            Account,
                            new ConnectorField("side", "Only money in, or out", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("credit", "Money in"), ("debit", "Money out")] },
                            new ConnectorField("settled_from", "Only those settled since: 2026-11-01", Place: ConnectorFieldPlace.None),
                            new ConnectorField("without_receipt", "Only those with no receipt yet", ConnectorFieldKind.Boolean, ConnectorFieldPlace.None),
                        ],
                        Pagination = new ConnectorPagination("transactions", "meta.next_page", "page", "per_page", 100, MaxItems: 10_000),
                        ReadOnly = true,
                        Run = (call, ct) =>
                        {
                            Dictionary<string, string> query = new() { ["bank_account_id"] = call.Inputs.Require("bank_account_id"), ["sort_by"] = "settled_at:desc", ["includes[]"] = "labels" };
                            if (call.Inputs.Text("side") is { } side)
                                query["side"] = side;
                            if (call.Inputs.Text("settled_from") is { } from)
                                query["settled_at_from"] = DateTimeOffset.TryParse(from, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset at) ? at.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture) : throw new ConnectorException($"'{from}' is not a date: 2026-11-01.");
                            if (call.Inputs.Flag("without_receipt") == true)
                                query["with_attachments"] = "false";
                            return call.Session.PaginateAsync(HttpMethod.Get, "v2/transactions", query, null, new ConnectorPagination("transactions", "meta.next_page", "page", "per_page", 100, MaxItems: 10_000), call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1), retryAll: true, ct);
                        },
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a transaction: its label, amount, counterparty, dates, category, labels and receipts.", Fields = [TransactionId], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, $"v2/transactions/{Uri.EscapeDataString(call.Inputs.Require("transaction_id"))}", new Dictionary<string, string> { ["includes[]"] = "labels" }, null, retryAll: true, ct).ConfigureAwait(false))?["transaction"]?.DeepClone(), 1) },
                    new ConnectorOperation
                    {
                        Id = "attach_receipt",
                        Label = "Attach receipt",
                        Description = "Attaches a receipt (a PDF, JPEG or PNG at a public address) to a transaction, as the accountant wants it.",
                        Fields = [TransactionId, new ConnectorField("file_url", "The receipt's public address", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("file_name", "Its file name: invoice-1001.pdf", Place: ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            string address = call.Inputs.Require("file_url");
                            byte[] file = await call.Session.DownloadAsync(address, ct).ConfigureAwait(false);
                            string fromAddress = Path.GetFileName(new Uri(address).AbsolutePath);
                            string name = call.Inputs.Text("file_name") ?? (fromAddress.Length > 0 ? fromAddress : "receipt.pdf");
                            string type = name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : name.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase) ? "image/jpeg" : "application/pdf";
                            string key = Guid.NewGuid().ToString();
                            await call.Session.SendContentAsync(HttpMethod.Post, $"v2/transactions/{Uri.EscapeDataString(call.Inputs.Require("transaction_id"))}/attachments", null, () =>
                            {
                                MultipartFormDataContent form = [];
                                ByteArrayContent part = new(file);
                                part.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(type);
                                form.Add(part, "file", name);
                                form.Headers.TryAddWithoutValidation("X-Qonto-Idempotency-Key", key);
                                return form;
                            }, retryAll: true, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(new JsonObject { ["attached"] = true, ["file_name"] = name }, 1);
                        },
                    },
                ]
            ),
            new ConnectorResource("label", "Label", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the labels transactions are sorted with.", Path = "v2/labels", ResultPath = "labels" }]),
            new ConnectorResource("membership", "Member", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the organization's members: their name, email address and role.", Path = "v2/memberships", ResultPath = "memberships" }]),
        ],
    };

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["errors"]?[0]?["detail"]) ?? ConnectorJson.Text(reply.Json?["detail"]) ?? ConnectorJson.Text(reply.Json?["message"]);
        return reply.Status switch
        {
            401 => "Qonto refused the login and secret key. Copy them again from Qonto: Settings, Integrations and partnerships, API key.",
            403 => $"Qonto does not allow this with a secret key{(said is null ? "" : $": {said}")}.",
            404 => "Qonto cannot find this account or transaction. Check its ID.",
            _ => said is null ? ConnectorJson.StatusMessage("Qonto", reply) : $"Qonto: {said}",
        };
    }
}

/// <summary>Pennylane's API, shared by its step and its agent tool.</summary>
public sealed class PennylaneService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(PennylaneOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

/// <summary>Qonto's API, shared by its step and its agent tool.</summary>
public sealed class QontoService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(QontoOperations.Definition, credentialsService, httpClientFactory, logger, configuration);
