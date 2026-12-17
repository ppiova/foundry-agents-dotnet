// Gulfwind Outfitters sales analyst: a Microsoft Agent Framework agent hosted in Microsoft Foundry.
// Hosting setup adapted from the C# hosted-agent samples in microsoft-foundry/foundry-samples (MIT).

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

var sales = SalesData.Load(Path.Combine(AppContext.BaseDirectory, "data", "sales.csv"));

// 1. The agent: same instructions you prototyped in Agent Builder, now in code.
AIAgent agent = new AIProjectClient(projectEndpoint, new DefaultAzureCredential())
    .AsAIAgent(
        model: deployment,
        name: "gulfwind-analyst",
        description: "Sales analyst for Gulfwind Outfitters (fictional Gulf Coast retailer).",
        instructions: """
            You are the sales analyst for Gulfwind Outfitters, a fictional Gulf Coast retailer.
            Always call the tools to get numbers. Never estimate or invent figures.
            Report revenue, gross profit and gross margin, and name the leaders.
            You only do commercial analysis. If asked about product safety or effectiveness,
            say that sales data cannot answer that.
            """,
        tools:
        [
            AIFunctionFactory.Create(sales.ListDimensions),
            AIFunctionFactory.Create(sales.Summarize),
        ]);

// 2. The three lines that turn it into a Foundry hosted agent (Responses protocol, port 8088).
var builder = AgentHost.CreateBuilder(args);
builder.Services.AddFoundryResponses(agent);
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

    [Description("Summarizes revenue, gross profit and gross margin grouped by month, region or category, with optional filters.")]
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
            .Select(g => (Name: g.Key, Revenue: g.Sum(r => r.Revenue), Profit: g.Sum(r => r.GrossProfit)))
            .OrderByDescending(g => g.Revenue)
            .Select(g => string.Format(Us, "{0}: revenue {1:C0}, gross profit {2:C0}, margin {3:P1}", g.Name, g.Revenue, g.Profit, g.Profit / g.Revenue));

        var result = string.Join("\n", lines);
        return result.Length > 0 ? result : "No rows match those filters.";
    }
}
