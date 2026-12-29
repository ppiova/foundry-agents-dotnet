// The policy decides what can be approved, so every rule has a test on the real seed data.

namespace GulfwindTeam.Tests;

public class RestockPolicyTests
{
    static async Task<IReadOnlyList<PolicyCheck>> CheckAsync(params (string Store, string Sku, int Quantity)[] lines) =>
        (await new RestockPolicy(new StubToolbox()).CheckAsync(
            new RestockPlan([.. lines.Select(l => new RestockLine(l.Store, l.Sku, l.Quantity, "test"))], "test"), "test", CancellationToken.None)).Checks;

    [Fact]
    public async Task Uncovered_lists_low_stock_without_open_orders_in_the_requested_stores()
    {
        var result = await new RestockPolicy(new StubToolbox()).CheckAsync(
            new RestockPlan([], "nothing"), "Plan the restock for Sarasota and Naples.", CancellationToken.None);
        // Sarasota GW-SUP-106 is covered by RO-1003, so only the Explorer and the SPF 50 are left.
        Assert.Equal(["Sarasota GW-SUP-116 (reorder quantity 30)", "Naples GW-SUN-50M (reorder quantity 120)"], result.Uncovered);
    }

    [Fact]
    public async Task Low_stock_line_within_reorder_quantity_passes()
    {
        var checks = await CheckAsync(("Sarasota", "GW-SUP-116", 30), ("Naples", "GW-SUN-50M", 120));
        Assert.All(checks, c => Assert.True(c.Passed, c.Reason));
    }

    [Fact]
    public async Task Item_with_an_open_order_fails()
    {
        var check = Assert.Single(await CheckAsync(("Sarasota", "GW-SUP-106", 30)));
        Assert.False(check.Passed);
        Assert.Contains("RO-1003", check.Reason);
    }

    [Fact]
    public async Task Quantity_above_reorder_quantity_fails()
    {
        var check = Assert.Single(await CheckAsync(("Sarasota", "GW-SUP-116", 31)));
        Assert.False(check.Passed);
        Assert.Contains("reorder quantity of 30", check.Reason);
    }

    [Fact]
    public async Task Item_above_its_reorder_point_fails()
    {
        var check = Assert.Single(await CheckAsync(("Sarasota", "GW-CHR-LOW", 10)));
        Assert.False(check.Passed);
    }

    [Fact]
    public async Task Repeated_lines_for_one_store_and_sku_all_fail()
    {
        var checks = await CheckAsync([.. Enumerable.Repeat(("Sarasota", "GW-SUP-116", 30), 10)]);
        Assert.Equal(10, checks.Count);
        Assert.All(checks, c => Assert.False(c.Passed));
    }

    [Fact]
    public async Task Repeated_lines_that_differ_only_in_casing_fail()
    {
        var checks = await CheckAsync(("Sarasota", "GW-SUP-116", 15), ("sarasota", "gw-sup-116", 15));
        Assert.All(checks, c => Assert.False(c.Passed));
    }

    [Fact]
    public async Task Store_and_sku_are_normalized()
    {
        var check = Assert.Single(await CheckAsync(("naples ", "gw-sun-50m", 120)));
        Assert.True(check.Passed, check.Reason);
        Assert.Equal("Naples", check.Line.Store);
        Assert.Equal("GW-SUN-50M", check.Line.Sku);
    }

    [Theory]
    [InlineData("Miami", "GW-SUP-116", 10)]
    [InlineData("St Petersburg", "GW-CHR-LOW", 5)]
    [InlineData("Sarasota", "GW-SUP-116", 0)]
    [InlineData("Sarasota", "GW-SUP-116", -5)]
    public async Task Unknown_store_or_invalid_quantity_fails(string store, string sku, int quantity)
    {
        var check = Assert.Single(await CheckAsync((store, sku, quantity)));
        Assert.False(check.Passed);
    }

    [Fact]
    public void Low_stock_parser_reads_the_inventory_server_format()
    {
        // A line exactly as gulfwind-inventory-mcp returns it from list_low_stock.
        const string text = """
            Low stock as of 2026-07-01
            Sarasota | GW-SUP-106 Gulfwind Cruiser 10'6" inflatable SUP | on hand 22 | reorder point 40 | suggested reorder 60 | supplier Gulf Paddle Co.
            Naples | GW-SUN-50M Reef-friendly mineral sunscreen SPF 50 | on hand 30 | reorder point 60 | suggested reorder 120 | supplier Coastline Labs
            """;
        var low = RestockPolicy.LowStock(text);
        Assert.Equal(60, low["GW-SUP-106"]);
        Assert.Equal(120, low["gw-sun-50m"]);
    }
}

public class ToolboxErrorTests
{
    [Fact]
    public void Conflict_keeps_only_the_api_message()
    {
        // Shape of the protocol error the toolbox returns for a 409 from the orders API (host shortened).
        const string error = """
            Request failed (remote): {
              "error": "Validation Error",
              "message": "('HTTP error 409: Conflict', 'http_client_error', {'curl': 'curl -X POST \\'https://ca-orders-api-x.azurecontainerapps.io/orders\\' -H \\'x-api-key: REDACTED\\' '}) | upstream response body: \"Order RO-1003 (approved) already covers GW-SUP-106 in Sarasota. No new draft was created.\"",
              "func_call_name": "createRestockOrderDraft"
            }
            """;
        var message = Toolbox.ErrorMessage(error);
        Assert.Equal("Order RO-1003 (approved) already covers GW-SUP-106 in Sarasota. No new draft was created.", message);
    }

    [Fact]
    public void Unknown_error_shape_reveals_nothing() =>
        Assert.Equal("The tool call failed.", Toolbox.ErrorMessage("curl -X POST https://ca-orders-api-x.azurecontainerapps.io/orders"));
}

public class ToolResultTextTests
{
    [Fact]
    public void File_search_snippets_are_kept()
    {
        // product_guides (file search) returns each snippet as an embedded resource, not as a text block.
        var result = new ModelContextProtocol.Protocol.CallToolResult
        {
            Content =
            [
                new ModelContextProtocol.Protocol.TextContentBlock { Text = "Inventory as of 2026-07-01" },
                new ModelContextProtocol.Protocol.EmbeddedResourceBlock
                {
                    Resource = new ModelContextProtocol.Protocol.TextResourceContents { Uri = "file://guide/", Text = "Gulfwind Cruiser: best for beginners." },
                },
            ],
        };
        Assert.Equal("Inventory as of 2026-07-01\nGulfwind Cruiser: best for beginners.", Toolbox.TextResultTool.TextOf(result));
    }
}
