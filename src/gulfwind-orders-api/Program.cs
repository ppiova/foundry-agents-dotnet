// Gulfwind Outfitters restock orders: a small REST API described with OpenAPI.
// Foundry Toolbox turns each operation into a tool and sends the API key stored in a Foundry connection.

using System.ComponentModel;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.OpenApi;

var builder = WebApplication.CreateBuilder(args);
var publicUrl = builder.Configuration["PUBLIC_URL"];

builder.Services.AddSingleton(OrderStore.Load(Path.Combine(AppContext.BaseDirectory, "data", "orders.json")));
// Numbers are numbers: keeps the OpenAPI schema (and the tokens the toolbox echoes back) small.
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.NumberHandling = JsonNumberHandling.Strict);
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.KnownIPNetworks.Clear();
    o.KnownProxies.Clear();
});
builder.Services.AddOpenApi(options =>
{
    options.OpenApiVersion = OpenApiSpecVersion.OpenApi3_0;
    options.AddDocumentTransformer((document, _, _) =>
    {
        document.Info = new OpenApiInfo
        {
            Title = "Gulfwind restock orders",
            Version = "v1",
            Description = "Restock orders for Gulfwind Outfitters stores (fictional). New orders are always created as drafts.",
        };
        if (!string.IsNullOrEmpty(publicUrl)) document.Servers = [new OpenApiServer { Url = publicUrl }];
        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes = new Dictionary<string, IOpenApiSecurityScheme>
        {
            ["apiKey"] = new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "x-api-key" },
        };
        document.Security = [new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference("apiKey", document)] = [] }];
        return Task.CompletedTask;
    });
});

var app = builder.Build();
app.UseForwardedHeaders();

// Every /orders call needs the key. Foundry keeps it in a project connection, never in the agent.
var apiKey = Encoding.UTF8.GetBytes(app.Configuration["API_KEY"] ?? "");
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/orders") &&
        (apiKey.Length == 0 || !CryptographicOperations.FixedTimeEquals(apiKey, Encoding.UTF8.GetBytes(context.Request.Headers["x-api-key"].ToString()))))
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return;
    }
    await next();
});

app.MapOpenApi("/openapi.json");
app.MapGet("/healthz", () => "ok").ExcludeFromDescription();

app.MapGet("/orders", (OrderStore orders,
        [Description("Optional store: Sarasota, Tampa, St. Petersburg or Naples.")] string? store,
        [Description("Optional status: draft, approved, shipped or received.")] string? status) =>
        orders.List(store, status))
    .WithName("listRestockOrders")
    .WithSummary("List restock orders, optionally filtered by store and status.");

app.MapGet("/orders/{id}", (OrderStore orders, [Description("Order ID, for example RO-1003.")] string id) =>
        orders.Get(id) is { } order ? Results.Ok(order) : Results.NotFound($"Order {id} not found."))
    .WithName("getRestockOrder")
    .WithSummary("Get one restock order by ID.")
    .Produces<RestockOrder>()
    .Produces<string>(StatusCodes.Status404NotFound);

// The only write the agent can trigger, so the rules live here, not in the prompt:
// known store and SKU, a sane quantity, and never a second open order for the same store and SKU.
app.MapPost("/orders", (OrderStore orders, NewRestockOrder request) =>
        Validate(request) is { } error ? Results.BadRequest(error)
        : orders.TryCreateDraft(request, out var order, out var existing) ? Results.Ok(order)
        : Results.Conflict($"Order {existing!.Id} ({existing.Status}) already covers {existing.Sku} in {existing.Store}. No new draft was created."))
    .WithName("createRestockOrderDraft")
    .WithSummary("Create a restock order as a draft. Drafts are not sent to the supplier until a person approves them. Returns 409 if an open order already exists for the store and SKU.")
    .Produces<RestockOrder>()
    .Produces<string>(StatusCodes.Status400BadRequest)
    .Produces<string>(StatusCodes.Status409Conflict);

app.Run();

static string? Validate(NewRestockOrder r) =>
    !OrderStore.Stores.Contains(r.Store ?? "", StringComparer.OrdinalIgnoreCase) ? $"Unknown store '{r.Store}'. Use one of: {string.Join(", ", OrderStore.Stores)}."
    : !OrderStore.Skus.Contains(r.Sku ?? "", StringComparer.OrdinalIgnoreCase) ? $"Unknown SKU '{r.Sku}'. Use one of: {string.Join(", ", OrderStore.Skus)}."
    : r.Quantity is < 1 or > 500 ? "Quantity must be between 1 and 500."
    : r.Note?.Length > 200 ? "Note must be 200 characters or fewer."
    : null;

record NewRestockOrder(
    [property: Description("Store: Sarasota, Tampa, St. Petersburg or Naples.")] string? Store,
    [property: Description("Product SKU, for example GW-SUP-116.")] string? Sku,
    [property: Description("Units to order, 1 to 500.")] int Quantity,
    [property: Description("Optional reason for the order, up to 200 characters.")] string? Note = null);

record RestockOrder(string Id, string Store, string Sku, int Quantity, string Status, string CreatedOn, string? ExpectedOn, string? Note);

sealed class OrderStore(IEnumerable<RestockOrder> seed)
{
    public static readonly string[] Stores = ["Sarasota", "Tampa", "St. Petersburg", "Naples"];
    public static readonly string[] Skus =
        ["GW-SUP-106", "GW-SUP-116", "GW-CHR-LOW", "GW-CHR-BKP", "GW-SNK-SET", "GW-SNK-FIN", "GW-SUN-50M", "GW-SUN-30S", "GW-COL-45", "GW-COL-SB"];
    static readonly string[] OpenStatuses = ["draft", "approved", "shipped"];

    readonly Dictionary<string, RestockOrder> orders = seed.ToDictionary(o => o.Id, StringComparer.OrdinalIgnoreCase);
    readonly Lock gate = new();
    int next = seed.Select(o => int.Parse(o.Id.AsSpan(3))).DefaultIfEmpty(1000).Max();

    public static OrderStore Load(string path) =>
        new(JsonSerializer.Deserialize<List<RestockOrder>>(File.ReadAllText(path), JsonSerializerOptions.Web) ?? []);

    public IEnumerable<RestockOrder> List(string? store, string? status)
    {
        lock (gate)
            return orders.Values
                .Where(o => (store is null || o.Store.Equals(store, StringComparison.OrdinalIgnoreCase)) &&
                            (status is null || o.Status.Equals(status, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(o => o.Id)
                .ToList();
    }

    public RestockOrder? Get(string id)
    {
        lock (gate) return orders.GetValueOrDefault(id);
    }

    // Check and insert under one lock, so two concurrent calls can't both create a draft.
    public bool TryCreateDraft(NewRestockOrder r, out RestockOrder? order, out RestockOrder? existing)
    {
        var store = Stores.First(s => s.Equals(r.Store, StringComparison.OrdinalIgnoreCase));
        var sku = Skus.First(s => s.Equals(r.Sku, StringComparison.OrdinalIgnoreCase));
        lock (gate)
        {
            existing = orders.Values.FirstOrDefault(o => o.Store == store && o.Sku == sku && OpenStatuses.Contains(o.Status));
            if (existing is not null) { order = null; return false; }
            order = new RestockOrder($"RO-{++next}", store, sku, r.Quantity, "draft",
                DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd"), null, r.Note);
            orders[order.Id] = order;
            return true;
        }
    }
}
