using System.Globalization;
using System.Text.Json.Nodes;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>
/// Shopify's Admin GraphQL API, version 2026-10 (read 2026-11-13), on the store's own address (acme.myshopify.com): orders, products
/// and customers. A store connects an app made in Shopify's Dev Dashboard and installed on it, by its client ID and secret: Shopify
/// gives a token for them that lasts a day, asked again when it ends. A custom app made in the store's admin before 2026 gives its
/// Admin API token (shpat_…) instead, used as it is. Shopify answers 200 even when it refuses: the failure is in errors or userErrors.
/// </summary>
public static class ShopifyOperations
{
    public const string TemplateId = "shopify";
    public const string ApiVersion = "2026-10";
    internal const string ClientSecretField = "client_secret";

    private const int PageSize = 100;
    private const string Money = "shopMoney { amount currencyCode }";
    private const string OrderFields = $"id legacyResourceId name createdAt email phone displayFinancialStatus displayFulfillmentStatus cancelledAt tags note totalPriceSet {{ {Money} }} customer {{ id displayName email }}";
    private const string OrderDetail = $"{OrderFields} subtotalPriceSet {{ {Money} }} totalShippingPriceSet {{ {Money} }} totalTaxSet {{ {Money} }} shippingAddress {{ name address1 address2 zip city province country phone }} lineItems(first: 100) {{ nodes {{ title variantTitle sku quantity originalUnitPriceSet {{ {Money} }} }} }}";
    private const string ProductFields = "id legacyResourceId title handle status vendor productType tags totalInventory createdAt updatedAt onlineStoreUrl";
    private const string ProductDetail = $"{ProductFields} descriptionHtml variants(first: 100) {{ nodes {{ id title sku price inventoryQuantity }} }}";
    private const string CustomerFields = "id legacyResourceId displayName firstName lastName defaultEmailAddress { emailAddress } defaultPhoneNumber { phoneNumber } tags numberOfOrders amountSpent { amount currencyCode } createdAt";

    private static readonly ConnectorPagination Pages = new("nodes", "pageInfo.endCursor", "after", "first", PageSize);

    private static readonly ConnectorField Query = new("query", "Shopify's search: status:open, created_at:>2026-11-01, email:anna@acme.co, tag:vip", Place: ConnectorFieldPlace.None);
    private static readonly ConnectorField OrderId = new("order_id", "The order: its ID, as in its address in the admin", Place: ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField ProductId = new("product_id", "The product: its ID, as in its address in the admin", Place: ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField CustomerId = new("customer_id", "The customer: its ID, as in its address in the admin", Place: ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField Title = new("title", "The product's name", Place: ConnectorFieldPlace.None);
    private static readonly ConnectorField DescriptionHtml = new("description_html", "Its description, in HTML", ConnectorFieldKind.LongText, ConnectorFieldPlace.None);
    private static readonly ConnectorField Vendor = new("vendor", "Its vendor or brand", Place: ConnectorFieldPlace.None);
    private static readonly ConnectorField ProductType = new("product_type", "Its type, as the store sorts them", Place: ConnectorFieldPlace.None);
    private static readonly ConnectorField Tags = new("tags", "Tags, separated by commas", Place: ConnectorFieldPlace.None);
    private static readonly ConnectorField ProductStatus = new("status", "Whether it is sold", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("DRAFT", "Draft"), ("ACTIVE", "Active"), ("ARCHIVED", "Archived")] };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "shopify",
        DisplayName = "Shopify",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://myshopify.com",
        Site = new ConnectorSite("shop", ".myshopify.com", $"/admin/api/{ApiVersion}"),
        Auth = ConnectorAuth.InHeader("X-Shopify-Access-Token"),
        TokenIssuer = new ConnectorTokenIssuer(["client_id", ClientSecretField], IssueAsync),
        ConnectionTest = new ConnectorSessionTest("graphql.json", answer => $"Connected to the Shopify store {ConnectorJson.Text(answer?["data"]?["shop"]?["name"]) ?? "of this connection"}.")
        {
            Body = new JsonObject { ["query"] = "query { shop { name myshopifyDomain } }" },
        },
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
                        Description = "Lists the orders, newest first: their name (#1001), date, customer, total, payment and fulfillment status. Shopify gives the last 60 days unless the app may read all orders.",
                        Fields = [Query],
                        Pagination = Pages,
                        ReadOnly = true,
                        Run = (call, ct) => NodesAsync(call, "orders", OrderFields, "sortKey: CREATED_AT, reverse: true", ct),
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads an order: its customer, address, lines, totals and statuses.", Fields = [OrderId], ReadOnly = true, Run = (call, ct) => OneAsync(call, "order", Gid("Order", call.Inputs.Require("order_id")), OrderDetail, ct) },
                    new ConnectorOperation
                    {
                        Id = "add_tags",
                        Label = "Add tags",
                        Description = "Adds tags to an order, keeping those it has.",
                        Fields = [OrderId, Tags with { Required = true }],
                        Run = (call, ct) => TagsAsync(call, Gid("Order", call.Inputs.Require("order_id")), ct),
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
                        Description = "Lists the products, by name: their status, vendor, type, tags and stock.",
                        Fields = [Query],
                        Pagination = Pages,
                        ReadOnly = true,
                        Run = (call, ct) => NodesAsync(call, "products", ProductFields, "sortKey: TITLE", ct),
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a product: its description and its variants with their price, SKU and stock.", Fields = [ProductId], ReadOnly = true, Run = (call, ct) => OneAsync(call, "product", Gid("Product", call.Inputs.Require("product_id")), ProductDetail, ct) },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Adds a product, a draft unless another status is set. Its price and stock are set on its variant in Shopify.",
                        Fields = [Title with { Required = true }, DescriptionHtml, Vendor, ProductType, Tags, ProductStatus with { DefaultValue = "DRAFT" }],
                        Run = (call, ct) =>
                        {
                            JsonObject product = Product(call);
                            product["status"] ??= "DRAFT";
                            return MutateAsync(call, "mutation ($product: ProductCreateInput!) { productCreate(product: $product) { product { " + ProductDetail + " } userErrors { field message } } }", new JsonObject { ["product"] = product }, "productCreate", "product", ct);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "update",
                        Label = "Update",
                        Description = "Changes a product: its name, description, vendor, type, tags (they replace those it has) or status. What is left empty stays as it is.",
                        Fields = [ProductId, Title, DescriptionHtml, Vendor, ProductType, Tags, ProductStatus],
                        Run = (call, ct) =>
                        {
                            JsonObject product = Product(call);
                            if (product.Count == 0)
                                throw new ConnectorException("Nothing to change: give a name, a description, a vendor, a type, tags or a status.");
                            product["id"] = Gid("Product", call.Inputs.Require("product_id"));
                            return MutateAsync(call, "mutation ($product: ProductUpdateInput!) { productUpdate(product: $product) { product { " + ProductDetail + " } userErrors { field message } } }", new JsonObject { ["product"] = product }, "productUpdate", "product", ct);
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
                        Label = "List",
                        Description = "Lists the customers, or finds them with a search (email:anna@acme.co, tag:vip): their name, email address, orders and amount spent.",
                        Fields = [Query],
                        Pagination = Pages,
                        ReadOnly = true,
                        Run = (call, ct) => NodesAsync(call, "customers", CustomerFields, "sortKey: UPDATED_AT, reverse: true", ct),
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a customer, with their addresses and last orders.", Fields = [CustomerId], ReadOnly = true, Run = (call, ct) => OneAsync(call, "customer", Gid("Customer", call.Inputs.Require("customer_id")), $"{CustomerFields} note addresses {{ address1 zip city country }} orders(first: 10, reverse: true) {{ nodes {{ name createdAt totalPriceSet {{ {Money} }} }} }}", ct) },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Adds a customer. Shopify refuses an email address or a phone number another customer has.",
                        Fields =
                        [
                            new ConnectorField("email", "Their email address", Place: ConnectorFieldPlace.None),
                            new ConnectorField("first_name", "Their first name", Place: ConnectorFieldPlace.None),
                            new ConnectorField("last_name", "Their last name", Place: ConnectorFieldPlace.None),
                            new ConnectorField("phone", "Their phone number, international: +33612345678", Place: ConnectorFieldPlace.None),
                            Tags,
                            new ConnectorField("note", "A note about them, seen in the admin", ConnectorFieldKind.LongText, ConnectorFieldPlace.None),
                        ],
                        Run = (call, ct) =>
                        {
                            JsonObject input = [];
                            foreach ((string field, string name) in new[] { ("email", "email"), ("first_name", "firstName"), ("last_name", "lastName"), ("phone", "phone"), ("note", "note") })
                            {
                                if (call.Inputs.Text(field) is { } value)
                                    input[name] = value;
                            }

                            if (call.Inputs.Text("tags") is { } tags)
                                input["tags"] = EmailConnectors.List(tags);
                            return input.ContainsKey("email") || input.ContainsKey("phone") || input.ContainsKey("lastName")
                                ? MutateAsync(call, "mutation ($input: CustomerInput!) { customerCreate(input: $input) { customer { " + CustomerFields + " } userErrors { field message } } }", new JsonObject { ["input"] = input }, "customerCreate", "customer", ct)
                                : throw new ConnectorException("Give the customer's email address, phone number or last name.");
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "add_tags",
                        Label = "Add tags",
                        Description = "Adds tags to a customer, keeping those they have.",
                        Fields = [CustomerId, Tags with { Required = true }],
                        Run = (call, ct) => TagsAsync(call, Gid("Customer", call.Inputs.Require("customer_id")), ct),
                    },
                ]
            ),
        ],
    };

    /// <summary>An ID as Shopify's GraphQL wants it: gid://shopify/Order/123, from 123 or from the gid itself.</summary>
    internal static string Gid(string kind, string id) =>
        id.StartsWith("gid://", StringComparison.Ordinal) ? id
        : long.TryParse(id.Trim().TrimStart('#'), NumberStyles.None, CultureInfo.InvariantCulture, out long number) ? $"gid://shopify/{kind}/{number}"
        : throw new ConnectorException($"'{id}' is not a Shopify {kind.ToLowerInvariant()} ID: the number at the end of its address in the admin.");

    /// <summary>Sends a query or a mutation and gives its data; a refusal said in errors is thrown, as a failure is.</summary>
    internal static async Task<JsonNode?> QueryAsync(ConnectorSession session, string query, JsonObject? variables, CancellationToken ct)
    {
        JsonObject body = new() { ["query"] = query };
        if (variables is not null)
            body["variables"] = variables;
        return (await session.SendAsync(HttpMethod.Post, "graphql.json", null, body, retryAll: query.StartsWith("query", StringComparison.Ordinal), ct).ConfigureAwait(false))?["data"];
    }

    // The client credentials grant: a token for a day, asked of the store with the app's ID and secret.
    private static async Task<ConnectorIssuedToken> IssueAsync(ConnectorTokenRequest request, CancellationToken ct)
    {
        if (!request.Fields.TryGetValue("client_id", out string? clientId) || !request.Fields.TryGetValue(ClientSecretField, out string? secret))
            throw new ConnectorException("The Shopify connection needs the app's client ID and client secret, or an Admin API access token.");

        int admin = request.BaseUrl.IndexOf("/admin/", StringComparison.Ordinal);
        string address = (admin > 0 ? request.BaseUrl[..admin] : request.BaseUrl.TrimEnd('/')) + "/admin/oauth/access_token";
        using FormUrlEncodedContent form = new([new("grant_type", "client_credentials"), new("client_id", clientId), new("client_secret", secret)]);
        using HttpResponseMessage response = await request.Http.PostAsync(address, form, ct).ConfigureAwait(false);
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
        {
            string? said = ConnectorJson.Text(answer?["error_description"]) ?? ConnectorJson.Text(answer?["error"]) ?? ConnectorJson.Text(answer?["errors"]);
            throw new ConnectorException($"Shopify did not give a token for this app{(said is null ? "" : $": {said}")}. Check the client ID and secret in the Dev Dashboard (Settings), and that the app is installed on this store.", (int)response.StatusCode);
        }

        int seconds = answer?["expires_in"] is JsonValue lasts && lasts.TryGetValue(out int s) ? s : 86_399;
        return new ConnectorIssuedToken(token, DateTimeOffset.UtcNow.AddSeconds(seconds));
    }

    private static JsonObject Product(ConnectorCall call)
    {
        JsonObject product = [];
        foreach ((string field, string name) in new[] { ("title", "title"), ("description_html", "descriptionHtml"), ("vendor", "vendor"), ("product_type", "productType"), ("status", "status") })
        {
            if (call.Inputs.Text(field) is { } value)
                product[name] = value;
        }

        if (call.Inputs.Text("tags") is { } tags)
            product["tags"] = EmailConnectors.List(tags);
        return product;
    }

    // A connection of Shopify's: nodes, with pageInfo's endCursor while hasNextPage.
    private static async Task<ConnectorOutcome> NodesAsync(ConnectorCall call, string connection, string fields, string sort, CancellationToken ct)
    {
        int wanted = call.Inputs.All ? 10_000 : Math.Max(call.Inputs.Limit, 1);
        string? search = call.Inputs.Text("query");
        JsonArray found = [];
        string? cursor = null;
        bool more;
        do
        {
            JsonObject variables = new() { ["first"] = Math.Min(PageSize, wanted - found.Count), ["after"] = cursor, ["query"] = search };
            JsonNode? page = (await QueryAsync(call.Session, $"query ($first: Int!, $after: String, $query: String) {{ {connection}(first: $first, after: $after, query: $query, {sort}) {{ nodes {{ {fields} }} pageInfo {{ hasNextPage endCursor }} }} }}", variables, ct).ConfigureAwait(false))?[connection];
            foreach (JsonNode? node in page?["nodes"] as JsonArray ?? [])
                found.Add(node?.DeepClone());
            more = page?["pageInfo"]?["hasNextPage"] is JsonValue next && next.TryGetValue(out bool has) && has;
            cursor = ConnectorJson.Text(page?["pageInfo"]?["endCursor"]);
        }
        while (more && cursor is not null && found.Count < wanted);

        return new ConnectorOutcome(found, found.Count, HasMore: more);
    }

    private static async Task<ConnectorOutcome> OneAsync(ConnectorCall call, string kind, string gid, string fields, CancellationToken ct)
    {
        JsonNode? data = await QueryAsync(call.Session, $"query ($id: ID!) {{ {kind}(id: $id) {{ {fields} }} }}", new JsonObject { ["id"] = gid }, ct).ConfigureAwait(false);
        return new ConnectorOutcome(data?[kind]?.DeepClone() ?? throw new ConnectorException($"Shopify cannot find this {kind}. Check its ID, and that the app may read {kind}s.", 404), 1);
    }

    private static async Task<ConnectorOutcome> MutateAsync(ConnectorCall call, string mutation, JsonObject variables, string name, string result, CancellationToken ct)
    {
        JsonNode? done = (await QueryAsync(call.Session, mutation, variables, ct).ConfigureAwait(false))?[name];
        if (done?["userErrors"] is JsonArray errors && errors.Count > 0)
            throw new ConnectorException("Shopify refused it: " + string.Join("; ", errors.Select(e => $"{(e?["field"] is JsonArray f ? string.Join('.', f.Select(ConnectorJson.Text)) + ": " : "")}{ConnectorJson.Text(e?["message"])}")));
        return new ConnectorOutcome(done?[result]?.DeepClone(), 1);
    }

    private static Task<ConnectorOutcome> TagsAsync(ConnectorCall call, string gid, CancellationToken ct) =>
        MutateAsync(call, "mutation ($id: ID!, $tags: [String!]!) { tagsAdd(id: $id, tags: $tags) { node { id } userErrors { field message } } }", new JsonObject { ["id"] = gid, ["tags"] = EmailConnectors.List(call.Inputs.Require("tags")) }, "tagsAdd", "node", ct);

    private static string? Failure(ConnectorReply reply)
    {
        JsonNode? errors = reply.Json?["errors"];
        string? said = errors is JsonArray list ? ConnectorJson.Text(list[0]?["message"]) : ConnectorJson.Text(errors);
        if (reply.Status is >= 200 and < 300 && said is null)
            return null;
        if (errors is JsonArray throttled && ConnectorJson.Text(throttled[0]?["extensions"]?["code"]) == "THROTTLED")
            return "Shopify asks to slow down: too many calls at once for this store. Try again in a moment.";
        return reply.Status switch
        {
            401 => "Shopify refused the token. With a Dev Dashboard app, check its client ID and secret; with an older custom app, copy its Admin API access token again.",
            402 => "This Shopify store is frozen: its plan is unpaid.",
            403 => $"Shopify does not allow this to this app{(said is null ? "" : $": {said}")}. Give the app the scope it needs (read_orders, write_products…) and release a new version.",
            404 => "Shopify cannot find this store. Check its name, as in acme.myshopify.com.",
            _ => said is null ? ConnectorJson.StatusMessage("Shopify", reply) : $"Shopify: {said}",
        };
    }
}

/// <summary>Shopify's API, shared by its step and its agent tool.</summary>
public sealed class ShopifyService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(ShopifyOperations.Definition, credentialsService, httpClientFactory, logger, configuration);
