using System.Text.Json.Nodes;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>
/// WooCommerce's REST API v3 (read 2026-11-19), on the store's own address (shop.acme.com/wp-json/wc/v3), with a REST API key: its
/// consumer key as the user of HTTP Basic, its consumer secret as the password, over https only. Orders and their notes, products,
/// customers. A list answers as it is, a page at a time, 100 at most.
/// </summary>
public static class WooCommerceOperations
{
    public const string TemplateId = "woocommerce";

    private static readonly ConnectorPagination Pages = new(string.Empty, string.Empty, "page", "per_page", 100) { PageNumber = true };

    private static readonly ConnectorField OrderId = new("order_id", "The order: its number", Place: ConnectorFieldPlace.Path) { Required = true };
    private static readonly ConnectorField ProductId = new("product_id", "The product: its ID", Place: ConnectorFieldPlace.Path) { Required = true };
    private static readonly ConnectorField CustomerId = new("customer_id", "The customer: their ID", Place: ConnectorFieldPlace.Path) { Required = true };
    private static readonly ConnectorField OrderStatus = new("status", "Its status", ConnectorFieldKind.Choice)
    {
        Choices = [("pending", "Pending payment"), ("processing", "Processing"), ("on-hold", "On hold"), ("completed", "Completed"), ("cancelled", "Cancelled"), ("refunded", "Refunded"), ("failed", "Failed")],
    };
    private static readonly ConnectorField Search = new("search", "Only those with these words", Place: ConnectorFieldPlace.Query);
    private static readonly ConnectorField Name = new("name", "The product's name");
    private static readonly ConnectorField RegularPrice = new("regular_price", "Its price, as text: 19.90");
    private static readonly ConnectorField SalePrice = new("sale_price", "Its sale price, as text: 14.90");
    private static readonly ConnectorField Sku = new("sku", "Its SKU");
    private static readonly ConnectorField Description = new("description", "Its description, in HTML", ConnectorFieldKind.LongText);
    private static readonly ConnectorField ShortDescription = new("short_description", "Its short description, in HTML", ConnectorFieldKind.LongText);
    private static readonly ConnectorField StockQuantity = new("stock_quantity", "How many are in stock (the stock is then managed)", ConnectorFieldKind.Number);
    private static readonly ConnectorField ProductStatus = new("product_status", "Whether it is published", ConnectorFieldKind.Choice) { Target = "status", Choices = [("draft", "Draft"), ("pending", "Pending review"), ("private", "Private"), ("publish", "Published")] };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "woocommerce",
        DisplayName = "WooCommerce",
        CredentialsTemplateId = TemplateId,
        TokenField = "consumer_secret",
        BaseUrl = "https://localhost",
        Site = ConnectorSite.OwnHost("store", "/wp-json/wc/v3"),
        Auth = ConnectorAuth.Basic("consumer_key"),
        ConnectionTest = new ConnectorSessionTest("orders?per_page=1", _ => "Connected to the WooCommerce store: the key may read its orders."),
        Failure = Failure,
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
                        Description = "Lists the orders, newest first: their number, status, total, customer, lines and addresses.",
                        Path = "orders",
                        Fields =
                        [
                            OrderStatus with { Place = ConnectorFieldPlace.Query, Description = "Only those with this status" },
                            new ConnectorField("after", "Only those placed after: 2026-11-01T00:00:00", Place: ConnectorFieldPlace.Query),
                            new ConnectorField("customer", "Only this customer's: their ID", ConnectorFieldKind.Number, ConnectorFieldPlace.Query),
                            Search,
                        ],
                        Pagination = Pages,
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads an order: its customer, lines, totals, addresses, payment and status.", Path = "orders/{order_id}", Fields = [OrderId] },
                    new ConnectorOperation
                    {
                        Id = "update_status",
                        Label = "Change status",
                        Description = "Moves an order to another status: completed (the customer gets WooCommerce's email), on hold, cancelled… A refund is made in WooCommerce, not here.",
                        Method = HttpMethod.Put,
                        Path = "orders/{order_id}",
                        Fields = [OrderId, OrderStatus with { Required = true }],
                    },
                    new ConnectorOperation
                    {
                        Id = "note",
                        Label = "Add note",
                        Description = "Adds a note to an order: private to the shop, or sent to the customer by email.",
                        Method = HttpMethod.Post,
                        Path = "orders/{order_id}/notes",
                        Fields = [OrderId, new ConnectorField("note", "The note", ConnectorFieldKind.LongText) { Required = true }, new ConnectorField("customer_note", "Sent to the customer by email", ConnectorFieldKind.Boolean) { DefaultValue = false }],
                    },
                ]
            ),
            new ConnectorResource(
                "product",
                "Product",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the products: their ID, name, SKU, price, stock and status.",
                        Path = "products",
                        Fields = [Search, new ConnectorField("sku_filter", "Only this SKU", Place: ConnectorFieldPlace.Query) { Target = "sku" }, ProductStatus with { Place = ConnectorFieldPlace.Query, Description = "Only those with this status" }],
                        Pagination = Pages,
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a product: its descriptions, prices, stock, categories and images.", Path = "products/{product_id}", Fields = [ProductId] },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Adds a simple product, a draft unless another status is set.",
                        Method = HttpMethod.Post,
                        Path = "products",
                        Fields = [Name with { Required = true }, RegularPrice, SalePrice, Sku, Description, ShortDescription, StockQuantity, ProductStatus with { DefaultValue = "draft" }],
                        ShapeBody = (_, body) => Product(body, creating: true),
                    },
                    new ConnectorOperation
                    {
                        Id = "update",
                        Label = "Update",
                        Description = "Changes a product: its name, prices, SKU, descriptions, stock or status. What is left empty stays as it is.",
                        Method = HttpMethod.Put,
                        Path = "products/{product_id}",
                        Fields = [ProductId, Name, RegularPrice, SalePrice, Sku, Description, ShortDescription, StockQuantity, ProductStatus],
                        ShapeBody = (_, body) => Product(body, creating: false),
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
                        Label = "List",
                        Description = "Lists the customers with an account, or finds one by email address.",
                        Path = "customers",
                        Fields = [new ConnectorField("email", "Only this email address", Place: ConnectorFieldPlace.Query), Search],
                        Pagination = Pages,
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a customer: their name, email address, addresses and orders' count.", Path = "customers/{customer_id}", Fields = [CustomerId] },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Makes a customer account. WooCommerce refuses an email address another account has.",
                        Method = HttpMethod.Post,
                        Path = "customers",
                        Fields = [new ConnectorField("email", "Their email address") { Required = true }, new ConnectorField("first_name", "Their first name"), new ConnectorField("last_name", "Their last name")],
                    },
                ]
            ),
        ],
    };

    private static JsonObject Product(JsonObject body, bool creating)
    {
        if (creating)
        {
            body["type"] = "simple";
            body["status"] ??= "draft";
        }

        if (body.ContainsKey("stock_quantity"))
            body["manage_stock"] = true;
        return body;
    }

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["message"]);
        return reply.Status switch
        {
            401 => "WooCommerce refused the key. Make one in WordPress: WooCommerce, Settings, Advanced, REST API, with the permissions it needs (Read/Write).",
            403 => $"WooCommerce does not allow this to this key{(said is null ? "" : $": {said}")}. A key made Read only cannot change anything.",
            404 => said?.Contains("route", StringComparison.OrdinalIgnoreCase) == true
                ? "This site does not answer as a WooCommerce store: check its address, and that WooCommerce and pretty permalinks are on."
                : "WooCommerce cannot find this order, product or customer. Check its number.",
            _ => said is null ? ConnectorJson.StatusMessage("WooCommerce", reply) : $"WooCommerce: {System.Net.WebUtility.HtmlDecode(said)}",
        };
    }
}

/// <summary>WooCommerce's API, shared by its step and its agent tool.</summary>
public sealed class WooCommerceService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(WooCommerceOperations.Definition, credentialsService, httpClientFactory, logger, configuration);
