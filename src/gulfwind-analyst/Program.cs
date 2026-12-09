// Gulfwind Outfitters analyst: a Microsoft Agent Framework agent hosted in Microsoft Foundry.
// Part 2: sales tools stay in-process; inventory, orders and product guides come from a Foundry Toolbox.
// Hosting and toolbox setup adapted from the C# hosted-agent samples in microsoft-foundry/foundry-samples (MIT).

#pragma warning disable OPENAI001 // Foundry Toolbox hosting APIs are experimental

using System.ComponentModel;
using System.Globalization;
using Azure.AI.AgentServer.Core;
using Azure.AI.Projects;
using Azure.Identity;
using DotNetEnv;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Foundry.Hosting;
using Microsoft.Extensions.AI;

Env.NoClobber().TraversePath().Load();

var projectEndpoint = new Uri(Environment.GetEnvironmentVariable("FOUNDRY_PROJECT_ENDPOINT")
    ?? throw new InvalidOperationException("FOUNDRY_PROJECT_ENDPOINT is not set."));
var deployment = Environment.GetEnvironmentVariable("AZURE_AI_MODEL_DEPLOYMENT_NAME") ?? "gpt-6-luna";
var toolboxName = Environment.GetEnvironmentVariable("TOOLBOX_NAME") ?? "gulfwind-toolbox";

var sales = SalesData.Load(Path.Combine(AppContext.BaseDirectory, "data", "sales.csv"));

// 1. The agent: local typed tools for sales. Toolbox tools are added by the host (step 3).
var credential = new DefaultAzureCredential();
AIAgent agent = new AIProjectClient(projectEndpoint, credential)
    .AsAIAgent(
        model: deployment,
        name: "gulfwind-analyst",
        description: "Sales and operations analyst for Gulfwind Outfitters (fictional Gulf Coast retailer).",
        instructions: """
            You are the sales and operations analyst for Gulfwind Outfitters, a fictional Gulf Coast retailer.
            Always call the tools to get numbers. Never estimate or invent figures.
            Report revenue, gross profit and gross margin, and name the leaders.
            Use the inventory tools for stock, and WeeksOfCover to turn stock into weeks of sales.
            Before you draft a restock order, check existing orders for that store and SKU so you never order twice.
            Restock orders are always drafts: say that a person must approve them before they reach the supplier.
            For product questions, search the product guides and name the guide you used.
            You only do commercial and operations analysis. If asked about product safety or effectiveness,
            say that sales data cannot answer that and point to the product label.
            """,
        tools:
        [
            AIFunctionFactory.Create(sales.ListDimensions),
            AIFunctionFactory.Create(sales.Summarize),
            AIFunctionFactory.Create(sales.WeeksOfCover),
        ]);

// 2. The three lines that turn it into a Foundry hosted agent (Responses protocol, port 8088).
var builder = AgentHost.CreateBuilder(args);
builder.Services.AddFoundryResponses(agent);

// 3. One line for the governed tools: the host discovers the toolbox's tools at startup and adds them
// to every request. Foundry calls them through the toolbox and injects the credentials; the agent holds none.
builder.Services.AddFoundryToolboxes(credential, toolboxName);

builder.RegisterProtocol("responses", endpoints => endpoints.MapFoundryResponses());

var app = builder.Build();
app.Run();

// Typed C# tools: the math is deterministic, the model only explains it.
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
        month ??= rows.Max(r => r.Month)!;
        var sold = rows.Where(r => r.Month == month &&
            r.Region.Equals(region, StringComparison.OrdinalIgnoreCase) &&
            r.Category.Equals(category, StringComparison.OrdinalIgnoreCase)).Sum(r => r.Units);
        if (sold == 0) return $"No sales for {category} in {region} in {month}.";

        var days = DateTime.DaysInMonth(int.Parse(month[..4], CultureInfo.InvariantCulture), int.Parse(month[5..], CultureInfo.InvariantCulture));
        var weeklyRate = sold * 7.0 / days;
        return string.Format(Us, "{0} {1}: {2:N0} units sold in {3}, about {4:N1} per week. {5:N0} units on hand cover {6:N1} weeks.",
            region, category, sold, month, weeklyRate, unitsOnHand, unitsOnHand / weeklyRate);
    }
}
