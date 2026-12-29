// Test doubles: a toolbox stub on the real seed data, and a chat client that replies from a script.

using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;

namespace GulfwindTeam.Tests;

sealed record StubOrder(string Id, string Store, string Sku, int Quantity, string Status, string CreatedOn, string? ExpectedOn, string? Note);

// Answers the three tools the desks call directly, in the same text formats as the Part 2 services.
sealed class StubToolbox : IToolboxClient
{
    static readonly string[] Stores = ["Sarasota", "Tampa", "St. Petersburg", "Naples"];
    readonly JsonElement inventory;
    int creates, next = 1004;

    public List<StubOrder> Orders { get; }
    public List<string> Calls { get; } = [];
    public int FailCreateOnCall { get; set; } = -1;
    public Action<StubToolbox, string>? BeforeCreate { get; set; }

    public StubToolbox()
    {
        inventory = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "data", "inventory.json"))).RootElement;
        Orders = JsonSerializer.Deserialize<List<StubOrder>>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "data", "orders.json")), JsonSerializerOptions.Web)!;
    }

    public IEnumerable<StubOrder> Drafts => Orders.Where(o => o.Id.CompareTo("RO-1004") > 0);

    public Task<string> CallAsync(string name, Dictionary<string, object?> arguments, CancellationToken cancellationToken)
    {
        Calls.Add(name);
        return Task.FromResult(name switch
        {
            "inventory___list_low_stock" => LowStock(arguments["store"] as string),
            "inventory___get_stock" => Stock(arguments["store"] as string, arguments["category"] as string),
            "orders___listRestockOrders" => JsonSerializer.Serialize(
                Orders.Where(o => o.Store.Equals(arguments["store"] as string, StringComparison.OrdinalIgnoreCase)), JsonSerializerOptions.Web),
            "orders___createRestockOrderDraft" => Create((Dictionary<string, object?>)arguments["body"]!),
            _ => throw new InvalidOperationException($"Unexpected tool {name}."),
        });
    }

    string Create(Dictionary<string, object?> body)
    {
        BeforeCreate?.Invoke(this, (string)body["sku"]!);
        if (++creates == FailCreateOnCall) throw new InvalidOperationException("orders___createRestockOrderDraft failed: 503 Service Unavailable");
        string store = (string)body["store"]!, sku = (string)body["sku"]!;
        var quantity = (int)body["quantity"]!;
        if (body["note"] is string { Length: > 200 }) return JsonSerializer.Serialize("Note must be 200 characters or fewer.");
        if (!Stores.Contains(store)) return JsonSerializer.Serialize($"Unknown store '{store}'.");
        if (!Regex.IsMatch(sku, "^GW-[A-Z0-9]+-[A-Z0-9]+$")) return JsonSerializer.Serialize($"Invalid SKU '{sku}'.");
        // Like the orders API: 409 if an open order already exists. The toolbox flags it as an error result,
        // and Toolbox.CallAsync turns an error result into an exception with the API's message.
        if (Orders.FirstOrDefault(o => o.Store == store && o.Sku == sku && o.Status is "draft" or "approved" or "shipped") is { } existing)
            throw new InvalidOperationException(
                $"orders___createRestockOrderDraft failed: Order {existing.Id} ({existing.Status}) already covers {sku} in {store}. No new draft was created.");
        var order = new StubOrder($"RO-{++next}", store, sku, quantity, "draft", "2026-07-01", null, body["note"] as string);
        Orders.Add(order);
        return JsonSerializer.Serialize(order, JsonSerializerOptions.Web);
    }

    public void AddOpenOrder(string store, string sku, int quantity) =>
        Orders.Add(new StubOrder($"RO-{++next}", store, sku, quantity, "draft", "2026-07-01", null, "added by another conversation"));

    IEnumerable<(string Store, string Sku, string Name, string Category, int OnHand, int ReorderPoint, int ReorderQuantity)> Rows() =>
        inventory.GetProperty("stock").EnumerateArray().Select(s =>
        {
            var product = inventory.GetProperty("products").EnumerateArray().Single(p => p.GetProperty("sku").GetString() == s.GetProperty("sku").GetString());
            return (s.GetProperty("store").GetString()!, s.GetProperty("sku").GetString()!, product.GetProperty("name").GetString()!,
                product.GetProperty("category").GetString()!, s.GetProperty("onHand").GetInt32(), s.GetProperty("reorderPoint").GetInt32(), s.GetProperty("reorderQuantity").GetInt32());
        });

    string LowStock(string? store)
    {
        var low = Rows().Where(r => r.OnHand <= r.ReorderPoint && (store is null || r.Store.Equals(store, StringComparison.OrdinalIgnoreCase))).ToList();
        return low.Count == 0 ? "No SKUs at or below their reorder point." : "Low stock as of 2026-07-01\n" + string.Join("\n", low.Select(r =>
            $"{r.Store} | {r.Sku} {r.Name} | on hand {r.OnHand} | reorder point {r.ReorderPoint} | suggested reorder {r.ReorderQuantity} | supplier Test"));
    }

    string Stock(string? store, string? category)
    {
        var rows = Rows().Where(r => (store is null || r.Store.Equals(store, StringComparison.OrdinalIgnoreCase)) &&
                                     (category is null || r.Category.Equals(category, StringComparison.OrdinalIgnoreCase))).ToList();
        return "Inventory as of 2026-07-01\n" + string.Join("\n", rows.Select(r => $"{r.Store} | {r.Sku} {r.Name} | on hand {r.OnHand} | reorder point {r.ReorderPoint} | ok")) + "\n" +
            string.Join("\n", rows.GroupBy(r => (r.Store, r.Category)).Select(g => $"Total {g.Key.Category} in {g.Key.Store}: {g.Sum(r => r.OnHand)} units on hand"));
    }
}

// A chat client that answers from a script: (all user text so far, call number) -> reply.
sealed class ScriptedChat(Func<string, int, string> reply) : IChatClient
{
    int calls;
    public List<string> Prompts { get; } = [];

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var prompt = string.Join("\n", messages.Where(m => m.Role == ChatRole.User).Select(m => m.Text));
        Prompts.Add(prompt);
        return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, reply(prompt, ++calls))));
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        foreach (var update in (await GetResponseAsync(messages, options, cancellationToken)).ToChatResponseUpdates()) yield return update;
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;
    public void Dispose() { }
}
