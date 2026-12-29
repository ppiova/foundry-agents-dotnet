// Sales tools from Parts 1 and 2: the math is deterministic, the model only explains it.

using System.ComponentModel;
using System.Globalization;

sealed record SaleRow(string Month, string Region, string Category, int Units, decimal UnitPrice, decimal UnitCost)
{
    public decimal Revenue => Units * UnitPrice;
    public decimal GrossProfit => Units * (UnitPrice - UnitCost);
}

sealed class SalesData(IReadOnlyList<SaleRow> rows)
{
    static readonly CultureInfo Us = CultureInfo.GetCultureInfo("en-US");

    public static SalesData Load(string path) => new(
        File.ReadLines(path).Skip(1)
            .Select(line => line.Split(','))
            .Select(c => new SaleRow(c[0], c[1], c[2],
                int.Parse(c[3], CultureInfo.InvariantCulture),
                decimal.Parse(c[4], CultureInfo.InvariantCulture),
                decimal.Parse(c[5], CultureInfo.InvariantCulture)))
            .ToList());

    [Description("Lists the months, regions and product categories available in the sales data.")]
    public string ListDimensions() =>
        $"Months: {string.Join(", ", rows.Select(r => r.Month).Distinct())}\n" +
        $"Regions: {string.Join(", ", rows.Select(r => r.Region).Distinct())}\n" +
        $"Categories: {string.Join(", ", rows.Select(r => r.Category).Distinct())}";

    [Description("Summarizes units sold, revenue, gross profit and gross margin grouped by month, region or category, with optional filters.")]
    public string Summarize(
        [Description("Group by: month, region or category.")] string groupBy,
        [Description("Optional region filter, for example Sarasota.")] string? region = null,
        [Description("Optional category filter, for example Paddleboards.")] string? category = null,
        [Description("Optional month filter in yyyy-MM format.")] string? month = null)
    {
        var filtered = rows.Where(r =>
            (region is null || r.Region.Equals(region, StringComparison.OrdinalIgnoreCase)) &&
            (category is null || r.Category.Equals(category, StringComparison.OrdinalIgnoreCase)) &&
            (month is null || r.Month == month));

        Func<SaleRow, string> key = groupBy.ToLowerInvariant() switch
        {
            "month" => r => r.Month,
            "region" => r => r.Region,
            "category" => r => r.Category,
            _ => throw new ArgumentException("groupBy must be month, region or category."),
        };

        var lines = filtered
            .GroupBy(key)
            .Select(g => (Name: g.Key, Units: g.Sum(r => r.Units), Revenue: g.Sum(r => r.Revenue), Profit: g.Sum(r => r.GrossProfit)))
            .OrderByDescending(g => g.Revenue)
            .Select(g => string.Format(Us, "{0}: units {1:N0}, revenue {2:C0}, gross profit {3:C0}, margin {4:P1}", g.Name, g.Units, g.Revenue, g.Profit, g.Profit / g.Revenue));

        var result = string.Join("\n", lines);
        return result.Length > 0 ? result : "No rows match those filters.";
    }

    [Description("Turns units on hand into weeks of cover, using the weekly sales rate of a region and category in one month.")]
    public string WeeksOfCover(
        [Description("Region, for example Sarasota.")] string region,
        [Description("Category, for example Paddleboards.")] string category,
        [Description("Units on hand, from the inventory tools.")] int unitsOnHand,
        [Description("Month that sets the sales rate, in yyyy-MM format. Defaults to the latest month.")] string? month = null)
    {
        month = ResolveMonth(month);
        var sold = rows.Where(r => r.Month == month &&
            r.Region.Equals(region, StringComparison.OrdinalIgnoreCase) &&
            r.Category.Equals(category, StringComparison.OrdinalIgnoreCase)).Sum(r => r.Units);
        if (sold == 0) return $"No sales for {category} in {region} in {month}.";

        var days = DateTime.DaysInMonth(int.Parse(month[..4], CultureInfo.InvariantCulture), int.Parse(month[5..], CultureInfo.InvariantCulture));
        var weeklyRate = sold * 7.0 / days;
        return string.Format(Us, "{0} {1}: {2:N0} units sold in {3}, about {4:N1} per week. {5:N0} units on hand cover {6:N1} weeks.",
            region, category, sold, month, weeklyRate, unitsOnHand, unitsOnHand / weeklyRate);
    }

    // Models write months in many ways ("2026-06", "June", "Jun 2026"). Turn them into the data's yyyy-MM,
    // taking the latest year in the data when no year is given.
    public string ResolveMonth(string? month)
    {
        var latest = rows.Max(r => r.Month)!;
        if (string.IsNullOrWhiteSpace(month)) return latest;
        string[] withYear = ["yyyy-MM", "yyyy-M", "MMMM yyyy", "MMM yyyy", "MMMM, yyyy", "MM/yyyy", "M/yyyy"];
        if (DateTime.TryParseExact(month.Trim(), withYear, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return date.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        if (DateTime.TryParseExact(month.Trim(), ["MMMM", "MMM"], CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
            return $"{latest[..4]}-{date.Month:00}";
        return month.Trim();
    }
}

// Weeks of cover for a whole category in one store. Stock comes from the inventory tool and the sales rate from
// the sales data, both in code, so the model cannot divide one SKU's stock by the whole category's sales rate.
sealed partial class CategoryCover(SalesData sales, IToolboxClient toolbox)
{
    [Description("Weeks of cover for a product category in one store: all units on hand in that category, divided by the category's weekly sales rate in one month.")]
    public async Task<string> WeeksOfCover(
        [Description("Store, for example Sarasota.")] string store,
        [Description("Category, for example Paddleboards.")] string category,
        [Description("Month that sets the sales rate, in yyyy-MM format. Defaults to the latest month.")] string? month = null,
        CancellationToken cancellationToken = default)
    {
        var stock = await toolbox.CallAsync("inventory___get_stock", new() { ["store"] = store, ["category"] = category }, cancellationToken);
        var total = CategoryTotal().Match(stock);
        return total.Success
            ? sales.WeeksOfCover(store, category, int.Parse(total.Groups["units"].Value, CultureInfo.InvariantCulture), month)
            : $"No stock found for {category} in {store}.";
    }

    // Our own MCP server's format: "Total Paddleboards in Sarasota: 36 units on hand"
    [System.Text.RegularExpressions.GeneratedRegex(@"^Total .+ in .+: (?<units>\d+) units on hand", System.Text.RegularExpressions.RegexOptions.Multiline)]
    private static partial System.Text.RegularExpressions.Regex CategoryTotal();
}
