// Weeks of cover is computed in code, per category and store, whatever month format the model sends.

namespace GulfwindTeam.Tests;

public class CategoryCoverTests
{
    static readonly CategoryCover Cover = new(SalesData.Load(Path.Combine(AppContext.BaseDirectory, "data", "sales.csv")), new StubToolbox());

    [Theory]
    [InlineData("2026-06")]
    [InlineData("June")]
    [InlineData("Jun 2026")]
    [InlineData("June 2026")]
    [InlineData(null)]
    public async Task Sarasota_paddleboards_cover_uses_the_whole_category(string? month)
    {
        // 36 boards on hand (22 Cruiser + 14 Explorer), 251 sold in June: about 0.6 weeks.
        var answer = await Cover.WeeksOfCover("Sarasota", "Paddleboards", month);
        Assert.Contains("36 units on hand cover 0.6 weeks", answer);
    }

    [Fact]
    public async Task Naples_sun_care_cover()
    {
        var answer = await Cover.WeeksOfCover("Naples", "Sun Care", "2026-06");
        Assert.Contains("cover 2.4 weeks", answer);
    }
}
