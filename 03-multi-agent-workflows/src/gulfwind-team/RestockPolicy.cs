// The restock policy, in code. The reviewer agent explains and judges; these checks decide what can be approved.

using System.Text.Json;
using System.Text.RegularExpressions;

// One result per plan line. Line is the normalized line (store and SKU spelled as the systems spell them):
// the order desk drafts exactly these lines.
sealed record PolicyCheck(RestockLine Line, bool Passed, string Reason);

// Checks: one per plan line. Uncovered: the low-stock items with no open order in the stores of the plan and
// the request, so the reviewer judges "did the plan miss something?" from data, not from memory.
sealed record PolicyResult(IReadOnlyList<PolicyCheck> Checks, IReadOnlyList<string> Uncovered);

sealed partial class RestockPolicy(IToolboxClient toolbox)
{
    public static readonly string[] Stores = ["Sarasota", "Tampa", "St. Petersburg", "Naples"];
    public static readonly string[] OpenStatuses = ["draft", "approved", "shipped"];

    public async Task<PolicyResult> CheckAsync(RestockPlan plan, string request, CancellationToken cancellationToken)
    {
        var checks = new List<PolicyCheck>();
        var uncovered = new List<string>();
        var lines = plan.Lines ?? [];

        // A plan has at most one line per store and SKU. Ten lines of 30 are 300 units, not ten small orders.
        var repeated = lines
            .GroupBy(l => (Store: l.Store?.Trim().ToUpperInvariant(), Sku: l.Sku?.Trim().ToUpperInvariant()))
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToHashSet();

        var byStore = lines.GroupBy(l => CanonicalStore(l.Store)).ToList();
        foreach (var group in byStore.Where(g => g.Key is null))
            checks.AddRange(group.Select(l => new PolicyCheck(l, false, $"Unknown store '{l.Store}'. Use one of: {string.Join(", ", Stores)}.")));

        var stores = byStore.Where(g => g.Key is not null).Select(g => g.Key!)
            .Union(Stores.Where(s => request.Contains(s, StringComparison.OrdinalIgnoreCase)));
        foreach (var store in stores)
        {
            var lowStock = LowStock(await toolbox.CallAsync("inventory___list_low_stock", new() { ["store"] = store }, cancellationToken));
            var openOrders = await OpenOrdersAsync(toolbox, store, cancellationToken);
            uncovered.AddRange(lowStock
                .Where(item => !openOrders.Any(o => o.Sku.Equals(item.Key, StringComparison.OrdinalIgnoreCase)))
                .Select(item => $"{store} {item.Key} (reorder quantity {item.Value})"));

            foreach (var line in byStore.FirstOrDefault(g => g.Key == store) ?? Enumerable.Empty<RestockLine>())
            {
                var sku = line.Sku?.Trim().ToUpperInvariant() ?? "";
                var normalized = line with { Store = store, Sku = sku };
                var open = openOrders.FirstOrDefault(o => o.Sku.Equals(sku, StringComparison.OrdinalIgnoreCase));
                checks.Add(
                    repeated.Contains((store.ToUpperInvariant(), sku)) ? new(normalized, false, $"The plan has more than one line for {sku} in {store}. Use one line per store and SKU.")
                    : line.Quantity < 1 ? new(normalized, false, $"{line.Quantity} is not a valid quantity for {sku} in {store}.")
                    : open is not null ? new(normalized, false, $"{open.Id} ({open.Status}, {open.Quantity} units) already covers {sku} in {store}.")
                    : !lowStock.TryGetValue(sku, out var suggested) ? new(normalized, false, $"{sku} in {store} is not at or below its reorder point.")
                    : line.Quantity > suggested ? new(normalized, false, $"{line.Quantity} units of {sku} in {store} is above the store's reorder quantity of {suggested}. Larger orders need a buyer's sign-off.")
                    : new(normalized, true, $"Low stock, no open order, within the reorder quantity of {suggested}."));
            }
        }
        return new(checks, uncovered);
    }

    public static string? CanonicalStore(string? store) =>
        Stores.FirstOrDefault(s => s.Equals(store?.Trim(), StringComparison.OrdinalIgnoreCase));

    // Open orders (draft, approved or shipped) for one store, from the orders API.
    public static async Task<List<OrderRow>> OpenOrdersAsync(IToolboxClient toolbox, string store, CancellationToken cancellationToken)
    {
        var json = await toolbox.CallAsync("orders___listRestockOrders", new() { ["store"] = store }, cancellationToken);
        var orders = JsonSerializer.Deserialize<List<OrderRow>>(json, JsonSerializerOptions.Web) ?? [];
        return [.. orders.Where(o => OpenStatuses.Contains(o.Status, StringComparer.OrdinalIgnoreCase))];
    }

    // Our own MCP server's format: "Sarasota | GW-SUP-116 ... | on hand 14 | reorder point 25 | suggested reorder 30 | ..."
    // The tests run this regex against the same text the server produces.
    public static Dictionary<string, int> LowStock(string text) =>
        LowStockLine().Matches(text).ToDictionary(m => m.Groups["sku"].Value, m => int.Parse(m.Groups["qty"].Value), StringComparer.OrdinalIgnoreCase);

    [GeneratedRegex(@"\| (?<sku>GW-[A-Z0-9]+-[A-Z0-9]+) .*?\| suggested reorder (?<qty>\d+)")]
    private static partial Regex LowStockLine();

    public sealed record OrderRow(string Id, string Sku, int Quantity, string Status);
}
