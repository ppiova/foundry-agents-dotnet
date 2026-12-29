// Gulfwind Outfitters inventory: a remote MCP server written with the official MCP C# SDK.
// Foundry Toolbox reaches it over Streamable HTTP and sends the API key stored in a Foundry connection.

using System.ComponentModel;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Server;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton(Inventory.Load(Path.Combine(AppContext.BaseDirectory, "data", "inventory.json")));
builder.Services
    .AddMcpServer()
    .WithHttpTransport(options => options.Stateless = true) // no session affinity needed behind the toolbox proxy
    .WithTools<InventoryTools>();

var app = builder.Build();

// Every MCP call needs the key. Foundry keeps it in a project connection, never in the agent.
var apiKey = Encoding.UTF8.GetBytes(app.Configuration["API_KEY"] ?? "");
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/mcp") &&
        (apiKey.Length == 0 || !CryptographicOperations.FixedTimeEquals(apiKey, Encoding.UTF8.GetBytes(context.Request.Headers["x-api-key"].ToString()))))
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return;
    }
    await next();
});

app.MapGet("/healthz", () => "ok");
app.MapMcp("/mcp");
app.Run();

[McpServerToolType]
sealed class InventoryTools(Inventory inventory)
{
    [McpServerTool(Name = "list_products", ReadOnly = true)]
    [Description("Lists Gulfwind products with SKU, name, category, retail price and supplier. Optionally filter by category.")]
    public string ListProducts(
        [Description("Optional category filter, for example Paddleboards.")] string? category = null)
    {
        var products = inventory.Products.Where(p => Matches(p.Category, category)).ToList();
        if (products.Count == 0) return $"No products in category '{category}'. Categories: {string.Join(", ", inventory.Products.Select(p => p.Category).Distinct())}.";
        return string.Join("\n", products.Select(p => $"{p.Sku}: {p.Name} | {p.Category} | ${p.Price} | supplier {p.Supplier}"));
    }

    [McpServerTool(Name = "get_stock", ReadOnly = true)]
    [Description("Returns units on hand, reorder point and stock status per SKU and store, plus totals. Filter by store, category or SKU.")]
    public string GetStock(
        [Description("Optional store: Sarasota, Tampa, St. Petersburg or Naples.")] string? store = null,
        [Description("Optional category, for example Paddleboards.")] string? category = null,
        [Description("Optional SKU, for example GW-SUP-106.")] string? sku = null)
    {
        var rows = inventory.Rows().Where(r =>
            Matches(r.Store, store) && Matches(r.Product.Category, category) && Matches(r.Product.Sku, sku)).ToList();
        if (rows.Count == 0)
            return "No stock rows match those filters. Stores: Sarasota, Tampa, St. Petersburg, Naples. " +
                $"Categories: {string.Join(", ", inventory.Products.Select(p => p.Category).Distinct())}.";

        var text = new StringBuilder($"Inventory as of {inventory.AsOf}\n");
        foreach (var r in rows)
            text.Append($"{r.Store} | {r.Product.Sku} {r.Product.Name} | on hand {r.OnHand} | reorder point {r.ReorderPoint} | {(r.IsLow ? "LOW" : "ok")}\n");
        foreach (var g in rows.GroupBy(r => (r.Store, r.Product.Category)))
            text.Append($"Total {g.Key.Category} in {g.Key.Store}: {g.Sum(r => r.OnHand)} units on hand\n");
        return text.ToString().TrimEnd();
    }

    [McpServerTool(Name = "list_low_stock", ReadOnly = true)]
    [Description("Lists SKUs at or below their reorder point, with the suggested reorder quantity. Optionally filter by store.")]
    public string ListLowStock(
        [Description("Optional store: Sarasota, Tampa, St. Petersburg or Naples.")] string? store = null)
    {
        var low = inventory.Rows().Where(r => r.IsLow && Matches(r.Store, store)).ToList();
        if (low.Count == 0) return $"No SKUs at or below their reorder point{(store is null ? "" : $" in {store}")}.";
        return $"Low stock as of {inventory.AsOf}\n" + string.Join("\n", low.Select(r =>
            $"{r.Store} | {r.Product.Sku} {r.Product.Name} | on hand {r.OnHand} | reorder point {r.ReorderPoint} | suggested reorder {r.ReorderQuantity} | supplier {r.Product.Supplier}"));
    }

    static bool Matches(string value, string? filter) =>
        filter is null || value.Equals(filter.Trim(), StringComparison.OrdinalIgnoreCase);
}

sealed record Product(string Sku, string Name, string Category, decimal Price, string Supplier);
sealed record StockEntry(string Store, string Sku, int OnHand, int ReorderPoint, int ReorderQuantity);
sealed record StockRow(string Store, Product Product, int OnHand, int ReorderPoint, int ReorderQuantity)
{
    public bool IsLow => OnHand <= ReorderPoint;
}

sealed record Inventory(string AsOf, List<Product> Products, List<StockEntry> Stock)
{
    public static Inventory Load(string path) =>
        JsonSerializer.Deserialize<Inventory>(File.ReadAllText(path), JsonSerializerOptions.Web)
        ?? throw new InvalidOperationException($"Cannot read {path}");

    public IEnumerable<StockRow> Rows() => Stock.Select(s =>
        new StockRow(s.Store, Products.Single(p => p.Sku == s.Sku), s.OnHand, s.ReorderPoint, s.ReorderQuantity));
}
