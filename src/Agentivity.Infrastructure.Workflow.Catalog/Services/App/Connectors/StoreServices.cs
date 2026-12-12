using System.Globalization;
using System.Net.Http.Headers;
using System.Security;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>
/// PrestaShop's Webservice (read 2026-12-02), at the shop's own address, with a webservice key (HTTP Basic, the key as the user and no
/// password): orders and their lines, order statuses (an order moved to one by an entry of its history, as in the back office),
/// products, their stock, and customers. It answers JSON when asked (Output-Format) but reads only XML: what is written is sent as
/// XML. Lists are filtered as filter[field]=value, sorted as sort=[id_DESC], cut as limit=offset,count. The core has no webhooks, so
/// PrestaShop has no trigger.
/// </summary>
public static class PrestaShopOperations
{
    public const string TemplateId = "prestashop";

    private const int PageSize = 100;

    private static readonly ConnectorField OrderId = new("order_id", "The order: its ID", ConnectorFieldKind.Number, ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField ProductId = new("product_id", "The product: its ID", ConnectorFieldKind.Number, ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField State = new("state_id", "The order status", ConnectorFieldKind.Number, ConnectorFieldPlace.None) { List = "states" };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "prestashop",
        DisplayName = "PrestaShop",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://localhost",
        Site = ConnectorSite.OwnHost("shop", "/api"),
        Auth = ConnectorAuth.BasicToken(string.Empty),
        Headers = new Dictionary<string, string> { ["Output-Format"] = "JSON" },
        ConnectionTest = new ConnectorSessionTest("orders?output_format=JSON&limit=1", _ => "Connected to the PrestaShop shop: the key may read its orders."),
        Failure = Failure,
        Lists =
        [
            new ConnectorList
            {
                Id = "states",
                Path = "order_states",
                Query = new Dictionary<string, string> { ["output_format"] = "JSON", ["display"] = "[id,name]" },
                Pagination = new ConnectorPagination("order_states", string.Empty, string.Empty, string.Empty, ConnectorListResult.MaxItems),
                ValuePath = "id",
                Label = item => Words(item["name"]),
            },
        ],
        Resources =
        [
            new ConnectorResource(
                "order",
                "Order",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the orders, newest first: their ID, reference, status, totals, payment, customer and dates.",
                        Fields =
                        [
                            new ConnectorField("customer_id", "Only this customer's: their ID", ConnectorFieldKind.Number, ConnectorFieldPlace.None),
                            State with { Description = "Only those in this status" },
                            new ConnectorField("reference", "Only this reference: XKBKNABJK", Place: ConnectorFieldPlace.None),
                            new ConnectorField("date_from", "Placed from: 2026-12-01", Place: ConnectorFieldPlace.None),
                            new ConnectorField("date_to", "Placed until: 2026-12-31", Place: ConnectorFieldPlace.None),
                        ],
                        ReadOnly = true,
                        Run = (call, ct) =>
                        {
                            Dictionary<string, string> query = [];
                            if (call.Inputs.Number("customer_id") is { } customer)
                                query["filter[id_customer]"] = customer.ToString(CultureInfo.InvariantCulture);
                            if (call.Inputs.Number("state_id") is { } state)
                                query["filter[current_state]"] = state.ToString(CultureInfo.InvariantCulture);
                            if (call.Inputs.Text("reference") is { } reference)
                                query["filter[reference]"] = reference;
                            if (call.Inputs.Text("date_from") is not null || call.Inputs.Text("date_to") is not null)
                            {
                                query["date"] = "1";
                                query["filter[date_add]"] = $"[{Day(call.Inputs.Text("date_from") ?? "2000-01-01", false)},{Day(call.Inputs.Text("date_to") ?? "2100-01-01", true)}]";
                            }

                            return ListAsync(call, "orders", query, ct);
                        },
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads an order: its customer, addresses, lines, totals, payment and status.", Fields = [OrderId], ReadOnly = true, Run = (call, ct) => OneAsync(call, $"orders/{Id(call, "order_id")}", "order", ct) },
                    new ConnectorOperation
                    {
                        Id = "lines",
                        Label = "Lines",
                        Description = "Lists an order's lines: product, reference, quantity, unit price and totals.",
                        Fields = [OrderId],
                        ReadOnly = true,
                        Run = (call, ct) => ListAsync(call, "order_details", new Dictionary<string, string> { ["filter[id_order]"] = Id(call, "order_id") }, ct),
                    },
                    new ConnectorOperation
                    {
                        Id = "set_status",
                        Label = "Change status",
                        Description = "Moves an order to another status (shipped, delivered, canceled…), as the back office does: PrestaShop emails the customer when the status says so and asked.",
                        Fields = [OrderId, State with { Required = true }, new ConnectorField("notify", "Send the status's email to the customer", ConnectorFieldKind.Boolean, ConnectorFieldPlace.None) { DefaultValue = true }],
                        Run = async (call, ct) =>
                        {
                            string xml = Xml("order_history", [("id_order", Id(call, "order_id")), ("id_order_state", Id(call, "state_id"))]);
                            Dictionary<string, string> query = new() { ["output_format"] = "JSON" };
                            if (call.Inputs.Flag("notify") != false)
                                query["sendemail"] = "1";
                            JsonNode? made = await call.Session.SendContentAsync(HttpMethod.Post, "order_histories", query, () => XmlContent(xml), retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome((made as JsonObject)?["order_history"]?.DeepClone() ?? made?.DeepClone(), 1);
                        },
                    },
                ]
            ),
            new ConnectorResource("order_status", "Order status", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the order statuses: their ID, name, and whether they mean paid, shipped or delivered.", ReadOnly = true, Run = (call, ct) => ListAsync(call, "order_states", [], ct) }]),
            new ConnectorResource(
                "product",
                "Product",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the products: their ID, name, reference, price, whether active, and category.",
                        Fields = [new ConnectorField("name", "Only those whose name holds these words", Place: ConnectorFieldPlace.None), new ConnectorField("reference", "Only this reference (SKU)", Place: ConnectorFieldPlace.None), new ConnectorField("active", "Only the active ones", ConnectorFieldKind.Boolean, ConnectorFieldPlace.None)],
                        ReadOnly = true,
                        Run = (call, ct) =>
                        {
                            Dictionary<string, string> query = [];
                            if (call.Inputs.Text("name") is { } name)
                                query["filter[name]"] = $"%[{name}]%";
                            if (call.Inputs.Text("reference") is { } reference)
                                query["filter[reference]"] = reference;
                            if (call.Inputs.Flag("active") == true)
                                query["filter[active]"] = "1";
                            return ListAsync(call, "products", query, ct);
                        },
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a product: its names, descriptions, prices, references, categories and combinations.", Fields = [ProductId], ReadOnly = true, Run = (call, ct) => OneAsync(call, $"products/{Id(call, "product_id")}", "product", ct) },
                ]
            ),
            new ConnectorResource(
                "stock",
                "Stock",
                [
                    new ConnectorOperation
                    {
                        Id = "get",
                        Label = "Read",
                        Description = "Reads a product's stock, or a combination's: the quantity on hand.",
                        Fields = [ProductId, new ConnectorField("combination_id", "Of this combination (size, color): its ID; the product's own when empty", ConnectorFieldKind.Number, ConnectorFieldPlace.None)],
                        ReadOnly = true,
                        Run = async (call, ct) => new ConnectorOutcome((await StockAsync(call, ct).ConfigureAwait(false)).DeepClone(), 1),
                    },
                    new ConnectorOperation
                    {
                        Id = "set",
                        Label = "Set quantity",
                        Description = "Sets the quantity on hand of a product, or of one of its combinations.",
                        Fields = [ProductId, new ConnectorField("combination_id", "Of this combination (size, color): its ID; the product's own when empty", ConnectorFieldKind.Number, ConnectorFieldPlace.None), new ConnectorField("quantity", "The quantity on hand", ConnectorFieldKind.Number, ConnectorFieldPlace.None) { Required = true }],
                        Run = async (call, ct) =>
                        {
                            int quantity = call.Inputs.Number("quantity") ?? throw new ConnectorException("Give the quantity: a whole number.");
                            JsonObject stock = await StockAsync(call, ct).ConfigureAwait(false);
                            string id = ConnectorJson.Text(stock["id"]) ?? throw new ConnectorException("PrestaShop gave the stock without its ID.");
                            // PUT writes the whole entry: its own values are sent back as they were, but the quantity.
                            List<(string, string)> values = [.. stock.Where(v => v.Value is JsonValue).Select(v => (v.Key, v.Key == "quantity" ? quantity.ToString(CultureInfo.InvariantCulture) : ConnectorJson.Text(v.Value) ?? string.Empty))];
                            string xml = Xml("stock_available", values);
                            JsonNode? saved = await call.Session.SendContentAsync(HttpMethod.Put, $"stock_availables/{id}", new Dictionary<string, string> { ["output_format"] = "JSON" }, () => XmlContent(xml), retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome((saved as JsonObject)?["stock_available"]?.DeepClone() ?? saved?.DeepClone(), 1);
                        },
                    },
                ]
            ),
            new ConnectorResource(
                "customer",
                "Customer",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "Find",
                        Description = "Finds customers by email address or last name, or lists the newest: their ID, name, email, newsletter and dates.",
                        Fields = [new ConnectorField("email", "Their email address", Place: ConnectorFieldPlace.None), new ConnectorField("last_name", "Their last name", Place: ConnectorFieldPlace.None)],
                        ReadOnly = true,
                        Run = (call, ct) =>
                        {
                            Dictionary<string, string> query = [];
                            if (call.Inputs.Text("email") is { } email)
                                query["filter[email]"] = email;
                            if (call.Inputs.Text("last_name") is { } last)
                                query["filter[lastname]"] = last;
                            return ListAsync(call, "customers", query, ct);
                        },
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a customer: their name, email, birthday, newsletter, groups and dates.", Fields = [new ConnectorField("customer_id", "The customer: their ID", ConnectorFieldKind.Number, ConnectorFieldPlace.None) { Required = true }], ReadOnly = true, Run = (call, ct) => OneAsync(call, $"customers/{Id(call, "customer_id")}", "customer", ct) },
                ]
            ),
        ],
    };

    /// <summary>A list, newest first, page by page (limit=offset,count): PrestaShop answers [] when nothing matches.</summary>
    private static async Task<ConnectorOutcome> ListAsync(ConnectorCall call, string resource, Dictionary<string, string> filters, CancellationToken ct)
    {
        int wanted = call.Inputs.All ? 10_000 : Math.Max(call.Inputs.Limit, 1);
        JsonArray items = [];
        while (true)
        {
            int size = Math.Min(PageSize, wanted - items.Count);
            Dictionary<string, string> query = new(filters) { ["output_format"] = "JSON", ["display"] = "full", ["sort"] = "[id_DESC]", ["limit"] = $"{items.Count},{size}" };
            JsonNode? page = await call.Session.SendAsync(HttpMethod.Get, resource, query, null, retryAll: true, ct).ConfigureAwait(false);
            JsonArray found = (page as JsonObject)?[resource] as JsonArray ?? [];
            foreach (JsonNode? item in found)
                items.Add(item?.DeepClone());
            if (found.Count < size || items.Count >= wanted)
                return new ConnectorOutcome(items, items.Count, HasMore: found.Count == size && items.Count >= wanted);
        }
    }

    private static async Task<ConnectorOutcome> OneAsync(ConnectorCall call, string path, string name, CancellationToken ct)
    {
        JsonNode? answer = await call.Session.SendAsync(HttpMethod.Get, path, new Dictionary<string, string> { ["output_format"] = "JSON" }, null, retryAll: true, ct).ConfigureAwait(false);
        return new ConnectorOutcome((answer as JsonObject)?[name]?.DeepClone() ?? answer?.DeepClone(), 1);
    }

    private static async Task<JsonObject> StockAsync(ConnectorCall call, CancellationToken ct)
    {
        Dictionary<string, string> query = new()
        {
            ["output_format"] = "JSON",
            ["display"] = "full",
            ["filter[id_product]"] = Id(call, "product_id"),
            ["filter[id_product_attribute]"] = (call.Inputs.Number("combination_id") ?? 0).ToString(CultureInfo.InvariantCulture),
        };
        JsonNode? answer = await call.Session.SendAsync(HttpMethod.Get, "stock_availables", query, null, retryAll: true, ct).ConfigureAwait(false);
        return ((answer as JsonObject)?["stock_availables"] as JsonArray)?.FirstOrDefault() as JsonObject
            ?? throw new ConnectorException("PrestaShop has no stock for this product (or combination). Check its ID, and that the key may read stock_availables.");
    }

    /// <summary>A resource as PrestaShop reads it: &lt;prestashop&gt;&lt;name&gt;&lt;field&gt;&lt;![CDATA[value]]&gt;… .</summary>
    public static string Xml(string name, IEnumerable<(string Field, string Value)> values)
    {
        StringBuilder xml = new($"<?xml version=\"1.0\" encoding=\"UTF-8\"?><prestashop><{name}>");
        foreach ((string field, string value) in values)
        {
            if (!Regex.IsMatch(field, "^[a-z_]+$"))
                continue;
            xml.Append('<').Append(field).Append('>').Append(SecurityElement.Escape(value)).Append("</").Append(field).Append('>');
        }

        return xml.Append($"</{name}></prestashop>").ToString();
    }

    private static HttpContent XmlContent(string xml)
    {
        ByteArrayContent content = new(Encoding.UTF8.GetBytes(xml));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = "utf-8" };
        return content;
    }

    // A name in every language is a list of {id, value}: the first.
    private static string? Words(JsonNode? name) => name is JsonArray languages ? ConnectorJson.Text(languages.FirstOrDefault()?["value"]) : ConnectorJson.Text(name);

    private static string Day(string day, bool end) => day.Length == 10 ? $"{day} {(end ? "23:59:59" : "00:00:00")}" : day;

    private static string Id(ConnectorCall call, string field) =>
        (call.Inputs.Number(field) ?? throw new ConnectorException($"Give the {field.Replace("_id", string.Empty, StringComparison.Ordinal).Replace('_', ' ')}'s ID: a number.")).ToString(CultureInfo.InvariantCulture);

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text((reply.Json?["errors"] as JsonArray)?.FirstOrDefault()?["message"]);
        return reply.Status switch
        {
            401 => "PrestaShop refused the key, or the key may not do this. In the back office (Advanced Parameters, Webservice), check the key, that it is on, and its permissions on this resource.",
            404 when said is null => "PrestaShop could not find this. Check the ID, and that the Webservice is on (with URL rewriting) at this address.",
            405 => "This key may not do this: in PrestaShop (Advanced Parameters, Webservice), give it the permission on this resource.",
            _ => said is null ? ConnectorJson.StatusMessage("PrestaShop", reply) : $"PrestaShop: {said}",
        };
    }
}

/// <summary>
/// BigCommerce's REST API (read 2026-12-02), at api.bigcommerce.com/stores/{store_hash}, with a store-level API account's access token
/// (X-Auth-Token): orders (v2: listed, read, their lines, their status changed), order statuses, products and variants (v3: price,
/// stock, visibility), and customers. Its triggers are webhooks made by API, which carry a header of ours holding the engine's secret.
/// </summary>
public static partial class BigCommerceOperations
{
    public const string TemplateId = "bigcommerce";

    private static readonly ConnectorField OrderId = new("order_id", "The order: its ID", ConnectorFieldKind.Number, ConnectorFieldPlace.Path) { Required = true };
    private static readonly ConnectorField ProductId = new("product_id", "The product: its ID", ConnectorFieldKind.Number, ConnectorFieldPlace.Path) { Required = true };
    private static readonly ConnectorField Status = new("status_id", "The order status", ConnectorFieldKind.Number, ConnectorFieldPlace.Query) { List = "statuses" };
    private static readonly ConnectorPagination OrderPages = new(string.Empty, string.Empty, "page", "limit", 250) { PageNumber = true };
    private static readonly ConnectorPagination DataPages = new("data", string.Empty, "page", "limit", 250) { PageNumber = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "bigcommerce",
        DisplayName = "BigCommerce",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.bigcommerce.com/stores",
        FindBaseUrl = new ConnectorBaseUrlFinder(["store_hash"], ["api.bigcommerce.com"], (request, _) => Task.FromResult(StoreAddress(request.Fields.TryGetValue("store_hash", out string? hash) ? hash : null))),
        Auth = ConnectorAuth.InHeader("X-Auth-Token"),
        Headers = new Dictionary<string, string> { ["Accept"] = "application/json" },
        ConnectionTest = new ConnectorSessionTest("v2/store", answer => $"Connected to BigCommerce: {ConnectorJson.Text(answer?["name"]) ?? "this store"}."),
        Failure = Failure,
        Lists =
        [
            new ConnectorList { Id = "statuses", Path = "v2/order_statuses", Pagination = new ConnectorPagination(string.Empty, string.Empty, string.Empty, string.Empty, ConnectorListResult.MaxItems), ValuePath = "id", Label = item => ConnectorJson.Text(item["custom_label"]) ?? ConnectorJson.Text(item["name"]) },
        ],
        Resources =
        [
            new ConnectorResource(
                "order",
                "Order",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the orders, newest first: their ID, status, totals, payment, customer and billing address.",
                        Path = "v2/orders?sort=date_created:desc",
                        Fields =
                        [
                            Status with { Description = "Only those in this status" },
                            new ConnectorField("customer_id", "Only this customer's: their ID", ConnectorFieldKind.Number, ConnectorFieldPlace.Query),
                            new ConnectorField("email", "Only those of this email address", Place: ConnectorFieldPlace.Query),
                            new ConnectorField("min_date_created", "Placed from: 2026-12-01T00:00:00Z", Place: ConnectorFieldPlace.Query) { Label = "From" },
                            new ConnectorField("max_date_created", "Placed until: 2026-12-31T23:59:59Z", Place: ConnectorFieldPlace.Query) { Label = "To" },
                        ],
                        Pagination = OrderPages,
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads an order: its status, totals, payment, customer, billing address and dates.", Path = "v2/orders/{order_id}", Fields = [OrderId] },
                    new ConnectorOperation { Id = "lines", Label = "Lines", Description = "Lists an order's lines: product, variant, SKU, quantity, prices and options.", Path = "v2/orders/{order_id}/products", Fields = [OrderId], Pagination = OrderPages },
                    new ConnectorOperation
                    {
                        Id = "set_status",
                        Label = "Change status",
                        Description = "Moves an order to another status: Shipped, Completed, Cancelled… BigCommerce emails the customer when the store says so for that status.",
                        Method = HttpMethod.Put,
                        Path = "v2/orders/{order_id}",
                        Fields = [OrderId, Status with { Place = ConnectorFieldPlace.Body, Required = true }],
                    },
                ]
            ),
            new ConnectorResource("order_status", "Order status", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the order statuses: their ID, name and the store's own label.", Path = "v2/order_statuses" }]),
            new ConnectorResource(
                "product",
                "Product",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the products, or those with words in their name, description or SKU: their ID, name, SKU, price, stock and visibility.",
                        Path = "v3/catalog/products",
                        Fields = [new ConnectorField("keyword", "Only those with these words", Place: ConnectorFieldPlace.Query), new ConnectorField("sku", "Only this SKU", Place: ConnectorFieldPlace.Query) { Label = "SKU" }, new ConnectorField("is_visible", "Only the visible ones (true) or hidden ones (false)", ConnectorFieldKind.Boolean, ConnectorFieldPlace.Query) { Label = "Visible" }],
                        Pagination = DataPages,
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a product with its variants: names, SKUs, prices, stock and options.", Path = "v3/catalog/products/{product_id}?include=variants", Fields = [ProductId], ResultPath = "data" },
                    new ConnectorOperation
                    {
                        Id = "update",
                        Label = "Update",
                        Description = "Changes a product's price, stock (when tracked on the product) or visibility.",
                        Fields = [ProductId, new ConnectorField("price", "Its price: 19.90", Place: ConnectorFieldPlace.None), new ConnectorField("inventory_level", "Its stock", ConnectorFieldKind.Number, ConnectorFieldPlace.None) { Label = "Stock" }, new ConnectorField("is_visible", "Shown in the store", ConnectorFieldKind.Boolean, ConnectorFieldPlace.None) { Label = "Visible" }],
                        Run = (call, ct) => PutAsync(call, $"v3/catalog/products/{Id(call, "product_id")}", ct),
                    },
                ]
            ),
            new ConnectorResource(
                "variant",
                "Variant",
                [
                    new ConnectorOperation
                    {
                        Id = "update",
                        Label = "Update",
                        Description = "Changes a variant's price or stock (when the product tracks stock by variant).",
                        Fields = [ProductId, new ConnectorField("variant_id", "The variant: its ID", ConnectorFieldKind.Number, ConnectorFieldPlace.None) { Required = true }, new ConnectorField("price", "Its price: 19.90", Place: ConnectorFieldPlace.None), new ConnectorField("inventory_level", "Its stock", ConnectorFieldKind.Number, ConnectorFieldPlace.None) { Label = "Stock" }],
                        Run = (call, ct) => PutAsync(call, $"v3/catalog/products/{Id(call, "product_id")}/variants/{Id(call, "variant_id")}", ct),
                    },
                ]
            ),
            new ConnectorResource(
                "customer",
                "Customer",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "Find",
                        Description = "Finds customers by email address or name, or lists them: their ID, name, email, phone, company and group.",
                        Path = "v3/customers",
                        Fields = [new ConnectorField("email", "Their email address", Place: ConnectorFieldPlace.Query) { Target = "email:in" }, new ConnectorField("name", "Words of their name", Place: ConnectorFieldPlace.Query) { Target = "name:like" }],
                        Pagination = DataPages,
                    },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Adds a customer.",
                        Fields = [new ConnectorField("email", "Their email address", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("first_name", "Their first name", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("last_name", "Their last name", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("phone", "Their phone", Place: ConnectorFieldPlace.None), new ConnectorField("company", "Their company", Place: ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            JsonObject customer = new() { ["email"] = call.Inputs.Require("email"), ["first_name"] = call.Inputs.Require("first_name"), ["last_name"] = call.Inputs.Require("last_name") };
                            foreach (string name in new[] { "phone", "company" })
                            {
                                if (call.Inputs.Text(name) is { } value)
                                    customer[name] = value;
                            }

                            // BigCommerce adds customers as a list, up to ten at a time.
                            JsonNode? made = await call.Session.SendAsync(HttpMethod.Post, "v3/customers", null, new JsonArray(customer), new Dictionary<string, string>(), retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome((made?["data"] as JsonArray)?.FirstOrDefault()?.DeepClone() ?? made?.DeepClone(), 1);
                        },
                    },
                ]
            ),
        ],
    };

    /// <summary>The store's API address, from its hash (abc123), its API path (stores/abc123/v3/) or its whole address.</summary>
    public static string StoreAddress(string? given)
    {
        string hash = (given ?? string.Empty).Trim().ToLowerInvariant();
        if (StoresPath().Match(hash) is { Success: true } inPath)
            hash = inPath.Groups[1].Value;
        return StoreHash().IsMatch(hash)
            ? $"https://api.bigcommerce.com/stores/{hash}"
            : throw new ConnectorException($"'{given}' is not a BigCommerce store hash: give it as in abc123, from the API path the API account shows (stores/abc123/v3/).");
    }

    private static async Task<ConnectorOutcome> PutAsync(ConnectorCall call, string path, CancellationToken ct)
    {
        JsonObject body = [];
        if (call.Inputs.Text("price") is { } price)
            body["price"] = decimal.TryParse(price.Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out decimal amount) ? amount : throw new ConnectorException($"'{price}' is not a price: give it as in 19.90.");
        if (call.Inputs.Number("inventory_level") is { } stock)
            body["inventory_level"] = stock;
        if (call.Operation.Fields.Any(f => f.Name == "is_visible") && call.Inputs.Flag("is_visible") is { } visible)
            body["is_visible"] = visible;
        if (body.Count == 0)
            throw new ConnectorException("Say what to change: the price, the stock or the visibility.");
        JsonNode? saved = await call.Session.SendAsync(HttpMethod.Put, path, null, body, retryAll: false, ct).ConfigureAwait(false);
        return new ConnectorOutcome(saved?["data"]?.DeepClone() ?? saved?.DeepClone(), 1);
    }

    private static string Id(ConnectorCall call, string field) =>
        (call.Inputs.Number(field) ?? throw new ConnectorException($"Give the {field.Replace("_id", string.Empty, StringComparison.Ordinal)}'s ID: a number.")).ToString(CultureInfo.InvariantCulture);

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300 and not 207)
            return null;
        string? title = ConnectorJson.Text(reply.Json?["title"]) ?? ConnectorJson.Text((reply.Json as JsonArray)?.FirstOrDefault()?["message"]);
        string? details = reply.Json?["errors"] is JsonObject errors && errors.Count > 0 ? string.Join("; ", errors.Select(e => $"{e.Key}: {ConnectorJson.Text(e.Value) ?? e.Value?.ToJsonString()}")) : null;
        return reply.Status switch
        {
            207 => $"BigCommerce took only part of it{(details is null ? "" : $": {details}")}.",
            401 => "BigCommerce refused the access token. Make a store-level API account again (Settings, API, Store-level API accounts) and copy its token.",
            403 => "This API account may not do this: give it the permission it needs (Orders, Products or Customers: modify) in BigCommerce.",
            429 => "BigCommerce is receiving too many calls for this store. Try again in a moment.",
            _ => title is null ? ConnectorJson.StatusMessage("BigCommerce", reply) : $"BigCommerce: {title}{(details is null ? "" : $" ({details})")}",
        };
    }

    [GeneratedRegex(@"stores/([a-z0-9]+)")]
    private static partial Regex StoresPath();

    [GeneratedRegex(@"^[a-z0-9]{4,20}$")]
    private static partial Regex StoreHash();
}

/// <summary>PrestaShop's Webservice, shared by its step and its agent tool.</summary>
public sealed class PrestaShopService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(PrestaShopOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

/// <summary>BigCommerce's API, shared by its step and its agent tool.</summary>
public sealed class BigCommerceService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(BigCommerceOperations.Definition, credentialsService, httpClientFactory, logger, configuration);
