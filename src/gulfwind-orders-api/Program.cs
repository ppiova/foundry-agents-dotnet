// Gulfwind Outfitters restock orders: a small REST API described with OpenAPI.
// Foundry Toolbox turns each operation into a tool and sends the API key stored in a Foundry connection.

using System.Collections.Concurrent;
using System.ComponentModel;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.OpenApi;

var builder = WebApplication.CreateBuilder(args);
var publicUrl = builder.Configuration["PUBLIC_URL"];

builder.Services.AddSingleton(OrderStore.Load(Path.Combine(AppContext.BaseDirectory, "data", "orders.json")));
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
var apiKey = app.Configuration["API_KEY"];
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/orders") &&
        (string.IsNullOrEmpty(apiKey) || context.Request.Headers["x-api-key"] != apiKey))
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

app.MapPost("/orders", (OrderStore orders, NewRestockOrder request) =>
        Validate(request) is { } error ? Results.BadRequest(error) : Results.Ok(orders.CreateDraft(request)))
    .WithName("createRestockOrderDraft")
    .WithSummary("Create a restock order as a draft. Drafts are not sent to the supplier until a person approves them.")
    .Produces<RestockOrder>()
    .Produces<string>(StatusCodes.Status400BadRequest);

app.Run();

static string? Validate(NewRestockOrder r) =>
    !OrderStore.Stores.Contains(r.Store, StringComparer.OrdinalIgnoreCase) ? $"Unknown store '{r.Store}'. Use one of: {string.Join(", ", OrderStore.Stores)}."
    : !Regex.IsMatch(r.Sku, "^GW-[A-Z0-9]+-[A-Z0-9]+$") ? $"Invalid SKU '{r.Sku}'. Expected a Gulfwind SKU such as GW-SUP-106."
    : r.Quantity is < 1 or > 500 ? "Quantity must be between 1 and 500."
    : null;

record NewRestockOrder(
    [property: Description("Store: Sarasota, Tampa, St. Petersburg or Naples.")] string Store,
    [property: Description("Product SKU, for example GW-SUP-116.")] string Sku,
    [property: Description("Units to order, 1 to 500.")] int Quantity,
    [property: Description("Optional reason for the order.")] string? Note = null);

record RestockOrder(string Id, string Store, string Sku, int Quantity, string Status, string CreatedOn, string? ExpectedOn, string? Note);

sealed class OrderStore(IEnumerable<RestockOrder> seed)
{
    public static readonly string[] Stores = ["Sarasota", "Tampa", "St. Petersburg", "Naples"];
    readonly ConcurrentDictionary<string, RestockOrder> orders = new(seed.ToDictionary(o => o.Id), StringComparer.OrdinalIgnoreCase);
    int next = 1004;

    public static OrderStore Load(string path) =>
        new(JsonSerializer.Deserialize<List<RestockOrder>>(File.ReadAllText(path), JsonSerializerOptions.Web) ?? []);

    public IEnumerable<RestockOrder> List(string? store, string? status) => orders.Values
        .Where(o => (store is null || o.Store.Equals(store, StringComparison.OrdinalIgnoreCase)) &&
                    (status is null || o.Status.Equals(status, StringComparison.OrdinalIgnoreCase)))
        .OrderBy(o => o.Id);

    public RestockOrder? Get(string id) => orders.GetValueOrDefault(id);

    public RestockOrder CreateDraft(NewRestockOrder r)
    {
        var store = Stores.First(s => s.Equals(r.Store, StringComparison.OrdinalIgnoreCase));
        var order = new RestockOrder($"RO-{Interlocked.Increment(ref next)}", store, r.Sku, r.Quantity, "draft",
            DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd"), null, r.Note);
        orders[order.Id] = order;
        return order;
    }
}
