using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>
/// The lines of a quote or an invoice, one per line as a person types them: "2 x Consulting day @ 600 (20%)", the quantity, the
/// product, the price before tax and the tax rate; only the product and the price are needed. A JSON array of lines is taken as it is.
/// </summary>
public static partial class QuoteLines
{
    public sealed record Line(string Name, decimal Quantity, decimal UnitPrice, decimal? TaxRate);

    [GeneratedRegex(@"^\s*(?:(?<quantity>\d+(?:[.,]\d+)?)\s*[x×*]\s*)?(?<name>.+?)\s*@\s*(?<price>\d+(?:[.,]\d+)?)\s*(?:€|eur)?\s*(?:\(\s*(?<tax>\d+(?:[.,]\d+)?)\s*%\s*\))?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex Written();

    private static decimal Number(string text) => decimal.Parse(text.Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture);

    public static IReadOnlyList<Line> Read(string? text)
    {
        string given = (text ?? string.Empty).Trim();
        List<Line> lines = [];
        if (given.StartsWith('['))
        {
            foreach (JsonNode? item in ConnectorJson.TryParse(given) as JsonArray ?? throw new ConnectorException("The lines are not a JSON array."))
            {
                string name = ConnectorJson.Text(item?["name"]) ?? throw new ConnectorException("Each line needs a name.");
                decimal price = Decimal(item?["price"] ?? item?["unit_price"]) ?? throw new ConnectorException($"The line '{name}' needs a price.");
                lines.Add(new Line(name, Decimal(item?["quantity"]) ?? 1, price, Decimal(item?["tax_rate"])));
            }
        }
        else
        {
            foreach (string line in given.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                Match match = Written().Match(line);
                if (!match.Success)
                    throw new ConnectorException($"'{line}' is not a line: write 2 x Consulting day @ 600 (20%), one per line.");
                lines.Add(new Line(match.Groups["name"].Value.Trim(), match.Groups["quantity"].Success ? Number(match.Groups["quantity"].Value) : 1, Number(match.Groups["price"].Value), match.Groups["tax"].Success ? Number(match.Groups["tax"].Value) : null));
            }
        }

        return lines.Count > 0 ? lines : throw new ConnectorException("Give at least one line: 2 x Consulting day @ 600 (20%).");
    }

    private static decimal? Decimal(JsonNode? value) => value switch
    {
        JsonValue number when number.TryGetValue(out decimal d) => d,
        JsonValue text when text.TryGetValue(out string? s) && decimal.TryParse(s.Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out decimal parsed) => parsed,
        _ => null,
    };
}

/// <summary>
/// Axonaut's API v2 (read 2026-11-20), with the account's API key (header userApiKey): companies, their contacts, quotes (listed, read,
/// made, marked accepted or refused), invoices (listed, read, made) and payments (listed). Axonaut gives its pages by a header and a
/// list as a bare array. Its webhooks are made in its settings only: no trigger.
/// </summary>
public static class AxonautOperations
{
    public const string TemplateId = "axonaut";
    private const int PageSize = 500;

    private static readonly ConnectorField CompanyId = new("company_id", "The company: its ID", ConnectorFieldKind.Number, ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField QuotationId = new("quotation_id", "The quote: its ID", ConnectorFieldKind.Number, ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField InvoiceId = new("invoice_id", "The invoice: its ID", ConnectorFieldKind.Number, ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField Lines = new("lines", "The lines, one per line: 2 x Consulting day @ 600 (20%)", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Required = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "axonaut",
        DisplayName = "Axonaut",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://axonaut.com/api/v2",
        Auth = ConnectorAuth.InHeader("userApiKey"),
        // Its answer holds the key itself: only the company's name is said.
        ConnectionTest = new ConnectorSessionTest("me", answer => $"Connected to Axonaut: {ConnectorJson.Text(answer?["account"]?[0]?["company_name"]) ?? ConnectorJson.Text(answer?["fullname"]) ?? "this account"}."),
        Failure = Failure,
        Resources =
        [
            new ConnectorResource(
                "company",
                "Company",
                [
                    new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the companies (customers, prospects, suppliers), or finds them by name: their ID, name, address and contacts.", Fields = [new ConnectorField("search", "Only those whose name has these words", Place: ConnectorFieldPlace.None), new ConnectorField("kind", "Only these", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("customer", "Customers"), ("prospect", "Prospects"), ("supplier", "Suppliers")] }], ReadOnly = true, Run = (call, ct) => PagesAsync(call, "companies", Filters(call, ("search", "search"), ("kind", null)), ct) },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a company: its address, contacts, SIRET and VAT number.", Fields = [CompanyId], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, $"companies/{Id(call, "company_id")}", null, null, retryAll: true, ct).ConfigureAwait(false))?.DeepClone(), 1) },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Adds a company, a prospect unless said, with a contact when an email address is given.",
                        Fields =
                        [
                            new ConnectorField("name", "Its name", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("customer", "A customer already, not a prospect", ConnectorFieldKind.Boolean, ConnectorFieldPlace.None),
                            new ConnectorField("street", "Its street", Place: ConnectorFieldPlace.None),
                            new ConnectorField("zip_code", "Its postal code", Place: ConnectorFieldPlace.None),
                            new ConnectorField("city", "Its city", Place: ConnectorFieldPlace.None),
                            new ConnectorField("country", "Its country", Place: ConnectorFieldPlace.None),
                            new ConnectorField("siret", "Its SIRET", Place: ConnectorFieldPlace.None),
                            new ConnectorField("contact", "Its contact: Anna Lee <anna@acme.co>", Place: ConnectorFieldPlace.None),
                        ],
                        Run = async (call, ct) =>
                        {
                            bool customer = call.Inputs.Flag("customer") == true;
                            JsonObject company = new() { ["name"] = call.Inputs.Require("name"), ["is_prospect"] = !customer, ["is_customer"] = customer };
                            foreach ((string field, string key) in new[] { ("street", "address_street"), ("zip_code", "address_zip_code"), ("city", "address_city"), ("country", "address_country"), ("siret", "siret") })
                            {
                                if (call.Inputs.Text(field) is { } value)
                                    company[key] = value;
                            }

                            if (call.Inputs.Text("contact") is { } contact && SignatureParties.Read(contact)[0] is { } person)
                                company["employees"] = new JsonArray(new JsonObject { ["firstname"] = person.FirstName, ["lastname"] = person.LastName ?? person.FirstName ?? person.Email, ["email"] = person.Email, ["is_billing_contact"] = true });
                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, "companies", null, company, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1);
                        },
                    },
                ]
            ),
            new ConnectorResource(
                "employee",
                "Contact",
                [
                    new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the contacts of the companies, or finds one by email address: their ID, name, company, email and phone.", Fields = [new ConnectorField("email", "Only this email address", Place: ConnectorFieldPlace.None)], ReadOnly = true, Run = (call, ct) => PagesAsync(call, "employees", Filters(call, ("email", "email")), ct) },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Adds a contact to a company.",
                        Fields = [CompanyId, new ConnectorField("first_name", "Their first name", Place: ConnectorFieldPlace.None), new ConnectorField("last_name", "Their last name", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("email", "Their email address", Place: ConnectorFieldPlace.None), new ConnectorField("phone", "Their phone", Place: ConnectorFieldPlace.None), new ConnectorField("job", "Their job", Place: ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            JsonObject employee = new() { ["company_id"] = call.Inputs.Number("company_id"), ["lastname"] = call.Inputs.Require("last_name") };
                            foreach ((string field, string key) in new[] { ("first_name", "firstname"), ("email", "email"), ("phone", "phone_number"), ("job", "job") })
                            {
                                if (call.Inputs.Text(field) is { } value)
                                    employee[key] = value;
                            }

                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, "employees", null, employee, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1);
                        },
                    },
                ]
            ),
            new ConnectorResource(
                "quotation",
                "Quote",
                [
                    new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the quotes: their ID, number, title, company, status (pending, accepted, refused), amounts and PDF address.", Fields = [new ConnectorField("status", "Only these", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("pending", "Pending"), ("accepted", "Accepted"), ("refused", "Refused")] }, new ConnectorField("company_id", "Only this company's", ConnectorFieldKind.Number, ConnectorFieldPlace.None), new ConnectorField("date_after", "Made after: 2026-11-01", Place: ConnectorFieldPlace.None)], ReadOnly = true, Run = (call, ct) => PagesAsync(call, "quotations", Filters(call, ("status", "status"), ("company_id", "company_id"), ("date_after", "date_after")), ct) },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a quote with its lines, amounts and PDF address.", Fields = [QuotationId], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, $"quotations/{Id(call, "quotation_id")}", null, null, retryAll: true, ct).ConfigureAwait(false))?.DeepClone(), 1) },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Makes a quote for a company, with its lines. It is pending until marked accepted or refused.",
                        Fields = [CompanyId, Lines, new ConnectorField("expiry_date", "It is valid until: 2026-12-31", Place: ConnectorFieldPlace.None), new ConnectorField("comments", "A comment on it", ConnectorFieldKind.LongText, ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            JsonObject quote = new() { ["company_id"] = call.Inputs.Number("company_id"), ["date"] = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), ["products"] = Products(call) };
                            if (call.Inputs.Text("expiry_date") is { } expiry)
                                quote["expiry_date"] = expiry;
                            if (call.Inputs.Text("comments") is { } comments)
                                quote["comments"] = comments;
                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, "quotations", null, quote, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "answer",
                        Label = "Mark accepted or refused",
                        Description = "Writes the customer's answer to a quote: accepted (Axonaut then makes its contract) or refused.",
                        Fields = [QuotationId, new ConnectorField("answer", "The answer", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Required = true, Choices = [("accepted", "Accepted"), ("refused", "Refused")] }],
                        Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Patch, $"quotations/{Id(call, "quotation_id")}/{(call.Inputs.Require("answer") == "accepted" ? "accepted" : "refused")}", null, null, retryAll: false, ct).ConfigureAwait(false))?.DeepClone() ?? new JsonObject { ["answer"] = call.Inputs.Require("answer") }, 1),
                    },
                ]
            ),
            new ConnectorResource(
                "invoice",
                "Invoice",
                [
                    new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the invoices: their ID, number, company, amounts, due date and whether they are paid.", Fields = [new ConnectorField("unpaid", "Only those not paid", ConnectorFieldKind.Boolean, ConnectorFieldPlace.None), new ConnectorField("date_after", "Dated after: 2026-11-01", Place: ConnectorFieldPlace.None)], ReadOnly = true, Run = (call, ct) => PagesAsync(call, "invoices", InvoiceFilters(call), ct) },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads an invoice with its lines, amounts, payments and PDF address.", Fields = [InvoiceId], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, $"invoices/{Id(call, "invoice_id")}", null, null, retryAll: true, ct).ConfigureAwait(false))?.DeepClone(), 1) },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Makes an invoice for a company, with its lines.",
                        Fields = [CompanyId, Lines, new ConnectorField("due_date", "It is due on: 2026-12-31", Place: ConnectorFieldPlace.None), new ConnectorField("order_number", "The customer's order number", Place: ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            JsonObject invoice = new() { ["company_id"] = call.Inputs.Number("company_id"), ["date"] = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), ["products"] = Products(call) };
                            if (call.Inputs.Text("due_date") is { } due)
                                invoice["due_date"] = due;
                            if (call.Inputs.Text("order_number") is { } order)
                                invoice["order_number"] = order;
                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, "invoices", null, invoice, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1);
                        },
                    },
                ]
            ),
            new ConnectorResource("payment", "Payment", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the payments received: their amount, date, invoice and company.", Fields = [new ConnectorField("invoice_id", "Only this invoice's", ConnectorFieldKind.Number, ConnectorFieldPlace.None)], ReadOnly = true, Run = (call, ct) => PagesAsync(call, "payments", Filters(call, ("invoice_id", "invoice_id")), ct) }]),
        ],
    };

    private static string Id(ConnectorCall call, string field) => (call.Inputs.Number(field) ?? throw new ConnectorException($"Give the {field.Replace("_id", string.Empty, StringComparison.Ordinal)}'s ID: a number.")).ToString(CultureInfo.InvariantCulture);

    private static Dictionary<string, string> Filters(ConnectorCall call, params (string Field, string? Parameter)[] filters)
    {
        Dictionary<string, string> query = [];
        foreach ((string field, string? parameter) in filters)
        {
            if (parameter is null)
            {
                // Axonaut says a company's kind by a flag of its own.
                if (call.Inputs.Text(field) is { } kind)
                    query[$"is_{kind}"] = "true";
            }
            else if ((call.Inputs.Text(field) ?? call.Inputs.Number(field)?.ToString(CultureInfo.InvariantCulture)) is { } value)
            {
                query[parameter] = value;
            }
        }

        return query;
    }

    // Axonaut's invoices take their dates as 01/11/2026, unlike its quotes.
    private static Dictionary<string, string> InvoiceFilters(ConnectorCall call)
    {
        Dictionary<string, string> query = [];
        if (call.Inputs.Flag("unpaid") == true)
            query["is_paid"] = "false";
        if (call.Inputs.Text("date_after") is { } after)
            query["date_after"] = DateTime.TryParseExact(after, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime day) ? day.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) : after;
        return query;
    }

    private static JsonArray Products(ConnectorCall call) =>
        [.. QuoteLines.Read(call.Inputs.Require("lines")).Select(line =>
        {
            JsonObject product = new() { ["name"] = line.Name, ["quantity"] = line.Quantity, ["price"] = line.UnitPrice };
            if (line.TaxRate is { } rate)
                product["tax_rate"] = rate;
            return (JsonNode)product;
        })];

    // The page goes in a header, and the answer is the page's items alone: a short page is the last.
    private static async Task<ConnectorOutcome> PagesAsync(ConnectorCall call, string path, Dictionary<string, string> query, CancellationToken ct)
    {
        int wanted = call.Inputs.All ? 10_000 : Math.Max(call.Inputs.Limit, 1);
        JsonArray found = [];
        bool more = false;
        for (int page = 1; found.Count < wanted; page++)
        {
            JsonArray items = await call.Session.SendAsync(HttpMethod.Get, path, query, null, new Dictionary<string, string> { ["page"] = page.ToString(CultureInfo.InvariantCulture) }, retryAll: true, ct).ConfigureAwait(false) as JsonArray ?? [];
            foreach (JsonNode? item in items.Take(wanted - found.Count))
                found.Add(item?.DeepClone());
            more = items.Count >= PageSize;
            if (!more)
                break;
        }

        return new ConnectorOutcome(found, found.Count, HasMore: more && found.Count >= wanted);
    }

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["error"]?["message"]) ?? ConnectorJson.Text(reply.Json?["error"]) ?? ConnectorJson.Text(reply.Json?["message"]);
        return reply.Status switch
        {
            400 when said is null => "Axonaut refused the call. Check the API key (Settings, API) and what was given.",
            401 or 403 => "Axonaut refused the API key. Copy it again from Axonaut: Settings, API.",
            404 => "Axonaut cannot find this company, quote or invoice. Check its ID.",
            _ => said is null ? ConnectorJson.StatusMessage("Axonaut", reply) : $"Axonaut: {said}",
        };
    }
}

/// <summary>
/// Sellsy's API v2 (read 2026-11-20), with a personal API client (its ID and secret): Sellsy gives a token for them that lasts an hour.
/// Companies, contacts, quotes (listed, read, made, marked sent), invoices (listed, read, made) and opportunities (listed). Sellsy's
/// webhooks can be made by API, but how it signs their calls is not said: no trigger until it is.
/// </summary>
public static class SellsyOperations
{
    public const string TemplateId = "sellsy";
    private const int PageSize = 100;

    private static readonly ConnectorField CompanyId = new("company_id", "The company: its ID", ConnectorFieldKind.Number, ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField EstimateId = new("estimate_id", "The quote: its ID", ConnectorFieldKind.Number, ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField InvoiceId = new("invoice_id", "The invoice: its ID", ConnectorFieldKind.Number, ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField Rows = new("lines", "The lines, one per line: 2 x Consulting day @ 600", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField TaxId = new("tax_id", "The tax of every line: its ID in Sellsy (Settings, Taxes)", ConnectorFieldKind.Number, ConnectorFieldPlace.None);

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "sellsy",
        DisplayName = "Sellsy",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.sellsy.com/v2",
        TokenIssuer = new ConnectorTokenIssuer(["client_id", "client_secret"], IssueAsync),
        ConnectionTest = new ConnectorSessionTest("scopes", answer => $"Connected to Sellsy, with {(answer as JsonArray)?.Count ?? 0} permission(s)."),
        Failure = Failure,
        Resources =
        [
            new ConnectorResource(
                "company",
                "Company",
                [
                    new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the companies, or finds one by its exact name or email address: their ID, name, type, email and phone.", Fields = [new ConnectorField("name", "Only this name", Place: ConnectorFieldPlace.None), new ConnectorField("email", "Only this email address", Place: ConnectorFieldPlace.None), new ConnectorField("type", "Only these", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("client", "Customers"), ("prospect", "Prospects"), ("supplier", "Suppliers")] }], ReadOnly = true, Run = (call, ct) => PagesAsync(call, "companies", Search(call, "name", "email", "type"), ct) },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a company.", Fields = [CompanyId], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, $"companies/{Id(call, "company_id")}", null, null, retryAll: true, ct).ConfigureAwait(false))?.DeepClone(), 1) },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Adds a company: a prospect unless said.",
                        Fields = [new ConnectorField("name", "Its name", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("type", "Its type", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("prospect", "Prospect"), ("client", "Customer"), ("supplier", "Supplier")], DefaultValue = "prospect" }, new ConnectorField("email", "Its email address", Place: ConnectorFieldPlace.None), new ConnectorField("phone", "Its phone", Place: ConnectorFieldPlace.None), new ConnectorField("website", "Its website", Place: ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            JsonObject company = new() { ["name"] = call.Inputs.Require("name"), ["type"] = call.Inputs.Text("type") ?? "prospect" };
                            foreach ((string field, string key) in new[] { ("email", "email"), ("phone", "phone_number"), ("website", "website") })
                            {
                                if (call.Inputs.Text(field) is { } value)
                                    company[key] = value;
                            }

                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, "companies", null, company, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1);
                        },
                    },
                ]
            ),
            new ConnectorResource(
                "contact",
                "Contact",
                [
                    new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the contacts, or finds one by email address: their ID, name, email, phone and position.", Fields = [new ConnectorField("email", "Only this email address", Place: ConnectorFieldPlace.None)], ReadOnly = true, Run = (call, ct) => PagesAsync(call, "contacts", Search(call, "email"), ct) },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Adds a contact.",
                        Fields = [new ConnectorField("first_name", "Their first name", Place: ConnectorFieldPlace.None), new ConnectorField("last_name", "Their last name", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("email", "Their email address", Place: ConnectorFieldPlace.None), new ConnectorField("phone", "Their phone", Place: ConnectorFieldPlace.None), new ConnectorField("position", "Their position", Place: ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            JsonObject contact = new() { ["last_name"] = call.Inputs.Require("last_name") };
                            foreach ((string field, string key) in new[] { ("first_name", "first_name"), ("email", "email"), ("phone", "phone_number"), ("position", "position") })
                            {
                                if (call.Inputs.Text(field) is { } value)
                                    contact[key] = value;
                            }

                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, "contacts", null, contact, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1);
                        },
                    },
                ]
            ),
            new ConnectorResource(
                "estimate",
                "Quote",
                [
                    new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the quotes, the latest first: their ID, number, subject, status, amounts and PDF address.", Fields = [new ConnectorField("status", "Only these", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("draft", "Draft"), ("sent", "Sent"), ("read", "Read"), ("accepted", "Accepted"), ("refused", "Refused"), ("expired", "Expired"), ("invoiced", "Invoiced")] }], ReadOnly = true, Run = (call, ct) => PagesAsync(call, "estimates", StatusSearch(call), ct) },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a quote with its lines, amounts and PDF address.", Fields = [EstimateId], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, $"estimates/{Id(call, "estimate_id")}", null, null, retryAll: true, ct).ConfigureAwait(false))?.DeepClone(), 1) },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Makes a draft quote for a customer or prospect company, with its lines.",
                        Fields = [CompanyId, Rows, TaxId, new ConnectorField("subject", "Its subject", Place: ConnectorFieldPlace.None), new ConnectorField("expiry_date", "It is valid until: 2026-12-31", Place: ConnectorFieldPlace.None), new ConnectorField("currency", "Its currency", Place: ConnectorFieldPlace.None) { DefaultValue = "EUR" }],
                        Run = async (call, ct) =>
                        {
                            JsonObject estimate = Document(call);
                            if (call.Inputs.Text("expiry_date") is { } expiry)
                                estimate["expiry_date"] = expiry;
                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, "estimates", null, estimate, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "status",
                        Label = "Change status",
                        Description = "Changes a quote's status: sent (Sellsy does not email it), or accepted, refused, cancelled.",
                        Fields = [EstimateId, new ConnectorField("new_status", "Its status", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Required = true, Choices = [("sent", "Sent"), ("accepted", "Accepted"), ("refused", "Refused"), ("cancelled", "Cancelled")] }],
                        Run = async (call, ct) =>
                        {
                            await call.Session.SendAsync(HttpMethod.Put, $"estimates/{Id(call, "estimate_id")}/status", null, new JsonObject { ["status"] = call.Inputs.Require("new_status") }, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(new JsonObject { ["estimate_id"] = call.Inputs.Number("estimate_id"), ["status"] = call.Inputs.Require("new_status") }, 1);
                        },
                    },
                ]
            ),
            new ConnectorResource(
                "invoice",
                "Invoice",
                [
                    new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the invoices, the latest first: their ID, number, status, amounts, due date and PDF address.", Fields = [new ConnectorField("status", "Only these", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("draft", "Draft"), ("due", "Due"), ("payinprogress", "Being paid"), ("paid", "Paid"), ("late", "Late"), ("cancelled", "Cancelled")] }], ReadOnly = true, Run = (call, ct) => PagesAsync(call, "invoices", StatusSearch(call), ct) },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads an invoice with its lines, amounts and PDF address.", Fields = [InvoiceId], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, $"invoices/{Id(call, "invoice_id")}", null, null, retryAll: true, ct).ConfigureAwait(false))?.DeepClone(), 1) },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Makes a draft invoice for a customer company, with its lines.",
                        Fields = [CompanyId, Rows, TaxId, new ConnectorField("subject", "Its subject", Place: ConnectorFieldPlace.None), new ConnectorField("due_date", "It is due on: 2026-12-31", Place: ConnectorFieldPlace.None), new ConnectorField("currency", "Its currency", Place: ConnectorFieldPlace.None) { DefaultValue = "EUR" }],
                        Run = async (call, ct) =>
                        {
                            JsonObject invoice = Document(call);
                            if (call.Inputs.Text("due_date") is { } due)
                                invoice["due_date"] = due;
                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, "invoices", null, invoice, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1);
                        },
                    },
                ]
            ),
            new ConnectorResource("opportunity", "Opportunity", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the opportunities, the latest first: their ID, name, amount, pipeline step, status and due date.", ReadOnly = true, Run = (call, ct) => PagesAsync(call, "opportunities", null, ct) }]),
        ],
    };

    private static string Id(ConnectorCall call, string field) => (call.Inputs.Number(field) ?? throw new ConnectorException($"Give the {field.Replace("_id", string.Empty, StringComparison.Ordinal)}'s ID: a number.")).ToString(CultureInfo.InvariantCulture);

    private static JsonObject? Search(ConnectorCall call, params string[] fields)
    {
        JsonObject filters = [];
        foreach (string field in fields)
        {
            if (call.Inputs.Text(field) is { } value)
                filters[field] = field == "type" ? new JsonArray(value) : value;
        }

        return filters.Count == 0 ? null : filters;
    }

    private static JsonObject? StatusSearch(ConnectorCall call) => call.Inputs.Text("status") is { } status ? new JsonObject { ["status"] = new JsonArray(status) } : null;

    private static JsonObject Document(ConnectorCall call)
    {
        int? tax = call.Inputs.Number("tax_id");
        JsonArray rows = [.. QuoteLines.Read(call.Inputs.Require("lines")).Select(line =>
        {
            JsonObject row = new() { ["type"] = "single", ["description"] = line.Name, ["unit_amount"] = line.UnitPrice.ToString(CultureInfo.InvariantCulture), ["quantity"] = line.Quantity.ToString(CultureInfo.InvariantCulture) };
            if (tax is { } taxId)
                row["tax_id"] = taxId;
            return (JsonNode)row;
        })];
        JsonObject document = new() { ["related"] = new JsonArray(new JsonObject { ["type"] = "company", ["id"] = call.Inputs.Number("company_id") }), ["currency"] = call.Inputs.Text("currency") ?? "EUR", ["rows"] = rows };
        if (call.Inputs.Text("subject") is { } subject)
            document["subject"] = subject;
        return document;
    }

    // A search is a POST of its filters; a list without them a GET. Each page names the next by an offset of Sellsy's own.
    private static async Task<ConnectorOutcome> PagesAsync(ConnectorCall call, string path, JsonObject? filters, CancellationToken ct)
    {
        int wanted = call.Inputs.All ? 10_000 : Math.Max(call.Inputs.Limit, 1);
        JsonArray found = [];
        string? offset = null;
        bool more = true;
        while (more && found.Count < wanted)
        {
            int asked = Math.Min(PageSize, wanted - found.Count);
            Dictionary<string, string> query = new() { ["limit"] = asked.ToString(CultureInfo.InvariantCulture), ["order"] = "created", ["direction"] = "desc" };
            if (offset is not null)
                query["offset"] = offset;
            JsonNode? page = filters is null
                ? await call.Session.SendAsync(HttpMethod.Get, path, query, null, retryAll: true, ct).ConfigureAwait(false)
                : await call.Session.SendAsync(HttpMethod.Post, $"{path}/search", query, new JsonObject { ["filters"] = filters.DeepClone() }, retryAll: true, ct).ConfigureAwait(false);
            JsonArray items = page?["data"] as JsonArray ?? [];
            foreach (JsonNode? item in items)
                found.Add(item?.DeepClone());
            offset = ConnectorJson.Text(page?["pagination"]?["offset"]);
            bool beforeTotal = page?["pagination"]?["total"] is not JsonValue total || !total.TryGetValue(out int all) || found.Count < all;
            more = items.Count >= asked && offset is not null && beforeTotal;
        }

        return new ConnectorOutcome(found, found.Count, HasMore: more);
    }

    private static async Task<ConnectorIssuedToken> IssueAsync(ConnectorTokenRequest request, CancellationToken ct)
    {
        if (!request.Fields.TryGetValue("client_id", out string? clientId) || !request.Fields.TryGetValue("client_secret", out string? secret))
            throw new ConnectorException("The Sellsy connection needs the API client's ID and secret.");
        using StringContent body = new(new JsonObject { ["grant_type"] = "client_credentials", ["client_id"] = clientId, ["client_secret"] = secret }.ToJsonString(), Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await request.Http.PostAsync("https://login.sellsy.com/oauth2/access-tokens", body, ct).ConfigureAwait(false);
        JsonNode? answer = ConnectorJson.TryParse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        if (!response.IsSuccessStatusCode || ConnectorJson.Text(answer?["access_token"]) is not { } token)
            throw new ConnectorException("Sellsy did not give a token. Check the API client's ID and secret, and that it is a personal client (Sellsy's Developer page).", (int)response.StatusCode);
        int seconds = answer?["expires_in"] is JsonValue lasts && lasts.TryGetValue(out int s) ? s : 3600;
        return new ConnectorIssuedToken(token, DateTimeOffset.UtcNow.AddSeconds(seconds));
    }

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        JsonNode? error = reply.Json?["error"];
        string? details = error?["details"] is JsonObject fields && fields.Count > 0 ? string.Join("; ", fields.Select(f => $"{f.Key}: {ConnectorJson.Text(f.Value) ?? f.Value?.ToJsonString()}")) : null;
        string? said = ConnectorJson.Text(error?["message"]) is { } message ? details is null ? message : $"{message} ({details})" : details;
        return reply.Status switch
        {
            401 => "Sellsy refused the token. Check the API client's ID and secret on Sellsy's Developer page.",
            402 => $"Sellsy's plan does not allow this{(said is null ? "" : $": {said}")}.",
            403 => $"Sellsy does not allow this to this API client{(said is null ? "" : $": {said}")}. Give it the permission it needs.",
            404 => "Sellsy cannot find this company, quote or invoice. Check its ID.",
            _ => said is null ? ConnectorJson.StatusMessage("Sellsy", reply) : $"Sellsy: {said}",
        };
    }
}

/// <summary>Axonaut's API, shared by its step and its agent tool.</summary>
public sealed class AxonautService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(AxonautOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

/// <summary>Sellsy's API, shared by its step and its agent tool.</summary>
public sealed class SellsyService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(SellsyOperations.Definition, credentialsService, httpClientFactory, logger, configuration);
