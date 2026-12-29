// The whole graph with scripted members: what gets drafted is decided by code, whatever the models answer.

using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;

namespace GulfwindTeam.Tests;

public class TeamWorkflowTests
{
    const string Restock = "Plan the restock for Sarasota and Naples. We expect July 4 weekend demand to double.";

    sealed class Team
    {
        public StubToolbox Toolbox { get; } = new();
        public ScriptedChat Analyst { get; init; } = new((_, _) => AnalystSays(restock: true));
        public ScriptedChat Planner { get; init; } = new((_, _) => Plan());
        public ScriptedChat Reviewer { get; set; } = new((_, _) => Review(true));

        AIAgent? agent;

        // One workflow instance for the whole test, like the hosted agent. Each call is a new conversation.
        public async Task<string> AskAsync(params string[] questions)
        {
            agent ??= TeamWorkflow.Build(
                new ChatClientAgent(Analyst, name: "analyst"),
                new ChatClientAgent(Planner, name: "planner"),
                new ChatClientAgent(Reviewer, name: "reviewer"),
                Toolbox).AsAIAgent(id: "gulfwind-team", name: "gulfwind-team", includeExceptionDetails: false);
            var session = await agent.CreateSessionAsync();
            var transcript = new List<string>();
            foreach (var question in questions)
                await foreach (var update in agent.RunStreamingAsync(question, session))
                    transcript.AddRange(update.Contents.OfType<TextContent>().Select(t => t.Text.Trim()));
            return string.Join("\n", transcript);
        }
    }

    static string AnalystSays(bool restock, string request = "") =>
        JsonSerializer.Serialize(new { answer = "Low: Sarasota GW-SUP-116 14; Naples GW-SUN-50M 30.", restockRequested = restock, request });

    static string Plan(params (string Store, string Sku, int Quantity)[] lines) =>
        JsonSerializer.Serialize(new { lines = lines.Select(l => new { store = l.Store, sku = l.Sku, quantity = l.Quantity, reason = "low stock" }), summary = "test" });

    static string Review(bool approved, string feedback = "Fine.") => JsonSerializer.Serialize(new { approved, feedback });

    static readonly (string, string, int)[] GoodPlan = [("Sarasota", "GW-SUP-116", 30), ("Naples", "GW-SUN-50M", 120)];

    [Fact]
    public async Task Plain_question_never_reaches_the_planner()
    {
        var team = new Team { Analyst = new((_, _) => AnalystSays(restock: false)) };
        await team.AskAsync("Which stores are running low on stock?");
        Assert.Empty(team.Planner.Prompts);
        Assert.Empty(team.Toolbox.Drafts);
    }

    [Fact]
    public async Task Approved_plan_is_drafted()
    {
        var team = new Team { Planner = new((_, _) => Plan(GoodPlan)) };
        var transcript = await team.AskAsync(Restock);
        Assert.Equal(["Sarasota GW-SUP-116 30", "Naples GW-SUN-50M 120"], team.Toolbox.Drafts.Select(o => $"{o.Store} {o.Sku} {o.Quantity}"));
        Assert.Contains("RO-1005", transcript);
    }

    [Fact]
    public async Task Policy_failure_overrides_the_reviewer_and_the_planner_revises_once()
    {
        var team = new Team { Planner = new((_, n) => n == 1 ? Plan(("Sarasota", "GW-SUP-116", 60)) : Plan(("Sarasota", "GW-SUP-116", 30))) };
        await team.AskAsync(Restock);
        Assert.Equal(2, team.Planner.Prompts.Count);
        Assert.Equal(30, Assert.Single(team.Toolbox.Drafts).Quantity);
    }

    [Fact]
    public async Task Second_rejection_escalates_and_drafts_nothing()
    {
        var team = new Team { Planner = new((_, _) => Plan(GoodPlan)), Reviewer = new((_, _) => Review(false, "Need 300.")) };
        var transcript = await team.AskAsync(Restock);
        Assert.Equal(TeamWorkflow.MaxRounds, team.Planner.Prompts.Count);
        Assert.Empty(team.Toolbox.Drafts);
        Assert.Contains("A person needs to decide", transcript);
    }

    [Fact]
    public async Task Repeated_lines_are_never_drafted()
    {
        var team = new Team { Planner = new((_, _) => Plan([.. Enumerable.Repeat(("Sarasota", "GW-SUP-116", 30), 10)])) };
        await team.AskAsync("Draft 300 Explorer boards for Sarasota.");
        Assert.Empty(team.Toolbox.Drafts);
    }

    [Fact]
    public async Task Lowercase_store_and_sku_are_drafted_as_the_systems_spell_them()
    {
        var team = new Team { Planner = new((_, _) => Plan(("sarasota", "gw-sup-116", 30))) };
        await team.AskAsync(Restock);
        var order = Assert.Single(team.Toolbox.Drafts);
        Assert.Equal(("Sarasota", "GW-SUP-116"), (order.Store, order.Sku));
    }

    [Fact]
    public async Task Failed_write_is_reported_and_the_other_lines_still_go_through()
    {
        var team = new Team { Planner = new((_, _) => Plan(GoodPlan)) };
        team.Toolbox.FailCreateOnCall = 1;
        var transcript = await team.AskAsync(Restock);
        Assert.Equal("GW-SUN-50M", Assert.Single(team.Toolbox.Drafts).Sku);
        Assert.Contains("Not drafted: Sarasota GW-SUP-116 x30 (", transcript);
    }

    [Fact]
    public async Task Order_desk_skips_an_item_another_conversation_drafted_during_review()
    {
        var team = new Team { Planner = new((_, _) => Plan(("Sarasota", "GW-SUP-116", 30))) };
        // The other conversation's draft lands after the policy check and before the order desk writes.
        team.Reviewer = new((_, _) => { team.Toolbox.AddOpenOrder("Sarasota", "GW-SUP-116", 30); return Review(true); });
        var transcript = await team.AskAsync(Restock);
        Assert.Single(team.Toolbox.Drafts);   // only the other conversation's order
        Assert.Contains("is already open", transcript);
    }

    [Fact]
    public async Task Same_request_twice_drafts_once()
    {
        var team = new Team { Planner = new((_, _) => Plan(GoodPlan)) };
        await team.AskAsync(Restock, Restock);
        Assert.Equal(2, team.Toolbox.Drafts.Count());
    }

    [Theory]
    [InlineData("Sure! Here is the plan: order 30 boards.")]
    [InlineData("{\"summary\":\"nothing\"}")]
    public async Task Invalid_plan_drafts_nothing_and_does_not_throw(string answer)
    {
        var team = new Team { Planner = new((_, _) => answer) };
        var transcript = await team.AskAsync(Restock);
        Assert.Equal(2, team.Planner.Prompts.Count);   // one retry
        Assert.Empty(team.Toolbox.Drafts);
        Assert.Contains("could not produce a valid plan", transcript);
    }

    [Fact]
    public async Task Invalid_review_never_approves()
    {
        var team = new Team { Planner = new((_, _) => Plan(GoodPlan)), Reviewer = new((_, _) => "Looks good to me!") };
        await team.AskAsync(Restock);
        Assert.Empty(team.Toolbox.Drafts);
    }

    [Fact]
    public async Task Invalid_analyst_answer_does_not_throw()
    {
        var team = new Team { Analyst = new((_, _) => "Hi there!") };
        var transcript = await team.AskAsync("hello");
        Assert.Contains("could not produce an answer", transcript);
        Assert.Empty(team.Planner.Prompts);
    }

    [Fact]
    public async Task Follow_up_question_keeps_the_earlier_turn()
    {
        var team = new Team
        {
            Analyst = new((prompt, n) => n == 1 ? AnalystSays(restock: false) : AnalystSays(restock: true, request: "Plan the restock for Sarasota and Naples.")),
            Planner = new((_, _) => Plan(GoodPlan)),
        };
        await team.AskAsync("Which stores are running low on stock?", "Plan the restock for those two stores.");
        Assert.Contains("Which stores are running low on stock?", team.Analyst.Prompts[1]);
        Assert.Contains("Plan the restock for Sarasota and Naples.", Assert.Single(team.Planner.Prompts));
    }

    [Fact]
    public async Task Conversations_do_not_share_history()
    {
        var team = new Team { Analyst = new((_, _) => AnalystSays(restock: false)) };
        await team.AskAsync("Which stores are running low on stock?");
        await team.AskAsync("How are paddleboard sales?");
        Assert.DoesNotContain("running low", team.Analyst.Prompts[1]);
    }

    [Fact]
    public async Task Conflict_from_the_orders_api_is_reported_and_the_other_lines_still_go_through()
    {
        var team = new Team { Planner = new((_, _) => Plan(GoodPlan)) };
        // Another conversation drafts the Explorer between the order desk's own check and its write,
        // so the orders API answers 409 for that line.
        team.Toolbox.BeforeCreate = (toolbox, sku) =>
        {
            if (sku == "GW-SUP-116" && !toolbox.Orders.Any(o => o.Sku == sku)) toolbox.AddOpenOrder("Sarasota", sku, 30);
        };
        var transcript = await team.AskAsync(Restock);
        Assert.Equal(["GW-SUP-116", "GW-SUN-50M"], team.Toolbox.Drafts.Select(o => o.Sku));   // the other conversation's, then ours
        Assert.Contains("Not drafted: Sarasota GW-SUP-116 x30 (", transcript);
        Assert.Contains("already covers GW-SUP-116 in Sarasota", transcript);
    }

    [Fact]
    public async Task Long_reasons_are_shortened_to_fit_the_orders_api()
    {
        var reason = string.Join(" ", Enumerable.Repeat("Doubled July 4 demand and 14 units on hand.", 10));
        var plan = JsonSerializer.Serialize(new { lines = new[] { new { store = "Sarasota", sku = "GW-SUP-116", quantity = 30, reason } }, summary = "test" });
        var team = new Team { Planner = new((_, _) => plan) };
        await team.AskAsync(Restock);
        Assert.True(Assert.Single(team.Toolbox.Drafts).Note!.Length <= 200);
    }
}
