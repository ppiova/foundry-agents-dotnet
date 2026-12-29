// The team's desks: workflow executors that pass one typed case file from member to member.
// Writer and reviewer loop adapted from the 07_WriterCriticWorkflow sample in microsoft/agent-framework (MIT).

using System.ComponentModel;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;

// The team's graph. Program.cs builds it with the real agents; the tests build it with scripted ones.
static class TeamWorkflow
{
    public const int MaxRounds = 2;   // the planner gets one revision; a second rejection goes to a person

    public static Workflow Build(AIAgent analyst, AIAgent planner, AIAgent reviewer, IToolboxClient toolbox)
    {
        var analystDesk = new AnalystDesk(analyst);
        var plannerDesk = new PlannerDesk(planner);
        var reviewerDesk = new ReviewerDesk(reviewer, new RestockPolicy(toolbox));
        var orderDesk = new OrderDesk(toolbox);
        var escalation = new EscalationDesk();

        return new WorkflowBuilder(analystDesk)
            .AddEdge<RestockCase>(analystDesk, plannerDesk, file => file is { NeedsPlan: true })
            .AddEdge(plannerDesk, reviewerDesk)
            .AddSwitch(reviewerDesk, route => route
                .AddCase<RestockCase>(file => file is { Review.Approved: true }, orderDesk)
                .AddCase<RestockCase>(file => file is { Round: < MaxRounds }, plannerDesk)
                .WithDefault(escalation))
            .Build();
    }
}

// What the members hand to each other. Each member reads only what it needs, never the whole chat.
sealed record RestockCase(string Request, string Findings, bool NeedsPlan, RestockPlan? Plan = null, Review? Review = null, int Round = 0);

sealed record Review(bool Approved, string Feedback);

[Description("The analyst's answer, and whether the user asked for a restock plan or restock orders.")]
sealed record AnalystReport(
    [property: Description("The answer for the user, with the numbers from the tools.")] string Answer,
    [property: Description("True only if the user asked to plan, draft or place restock orders.")] bool RestockRequested,
    [property: Description("The user's request as one self-contained sentence, with stores and items from earlier turns spelled out.")] string Request);

[Description("A restock plan: one line per store and SKU.")]
sealed record RestockPlan(
    [property: Description("Order lines. Empty if nothing should be ordered.")] List<RestockLine> Lines,
    [property: Description("One or two sentences on the reasoning, including items you chose not to order.")] string Summary);

sealed record RestockLine(
    [property: Description("Store: Sarasota, Tampa, St. Petersburg or Naples.")] string Store,
    [property: Description("SKU, for example GW-SUP-116.")] string Sku,
    [property: Description("Units to order.")] int Quantity,
    [property: Description("Short reason, with the numbers behind it. One sentence, under 200 characters.")] string Reason);

[Description("The reviewer's decision on a restock plan.")]
sealed record ReviewDecision(
    [property: Description("True if the plan can go to the order desk as drafts.")] bool Approved,
    [property: Description("What the planner must change, or a one-line approval note.")] string Feedback);

// 1. Analyst: answers the question. Starts the workflow, so it speaks the chat protocol of the hosted agent.
// The last few turns live in workflow state, which the hosting layer keeps per conversation, so "those two stores"
// in a follow-up still means something. The desk itself keeps nothing between conversations.
sealed class AnalystDesk(AIAgent analyst) : ChatProtocolExecutor("analyst", new() { AutoSendTurnToken = false }, declareCrossRunShareable: true)
{
    const string HistoryKey = "history";
    const int MaxTurns = 4;

    protected override ProtocolBuilder ConfigureProtocol(ProtocolBuilder protocolBuilder) =>
        base.ConfigureProtocol(protocolBuilder).SendsMessage<RestockCase>();

    protected override async ValueTask TakeTurnAsync(List<ChatMessage> messages, IWorkflowContext context, bool? emitEvents, CancellationToken cancellationToken = default)
    {
        var question = string.Join("\n", messages.Where(m => m.Role == ChatRole.User).Select(m => m.Text));
        var history = await context.ReadStateAsync<List<string>>(HistoryKey, cancellationToken: cancellationToken) ?? [];
        var prompt = history.Count == 0 ? question : $"""
            Earlier in this conversation:
            {string.Join("\n", history)}

            Now the user asks: {question}
            """;

        var report = await Member.TryRunAsync<AnalystReport>(analyst, prompt, r => !string.IsNullOrWhiteSpace(r.Answer), context, cancellationToken);
        if (report is null)
        {
            await Member.SayAsync(context, analyst, "I could not produce an answer this time. Please ask again.", cancellationToken);
            return;
        }

        await Member.SayAsync(context, analyst, report.Answer, cancellationToken);
        history = [.. history, $"User: {question}", $"Analyst: {report.Answer}"];
        await context.QueueStateUpdateAsync(HistoryKey, history.TakeLast(MaxTurns * 2).ToList(), cancellationToken: cancellationToken);

        var request = string.IsNullOrWhiteSpace(report.Request) ? question : report.Request;
        await context.SendMessageAsync(new RestockCase(request, report.Answer, report.RestockRequested), cancellationToken: cancellationToken);
    }
}

// 2. Inventory planner: proposes order lines. Reads inventory and orders, cannot write.
[SendsMessage(typeof(RestockCase))]
sealed class PlannerDesk(AIAgent planner) : Executor<RestockCase>("planner", declareCrossRunShareable: true)
{
    public override async ValueTask HandleAsync(RestockCase file, IWorkflowContext context, CancellationToken cancellationToken = default)
    {
        var prompt = $"""
            Request: {file.Request}
            Analyst findings: {file.Findings}
            """;
        if (file.Review is { } review)
            prompt += $"""

                Your previous plan: {JsonSerializer.Serialize(file.Plan, JsonSerializerOptions.Web)}
                The reviewer sent it back: {review.Feedback}
                Revise the plan to address every point.
                """;

        var plan = await Member.TryRunAsync<RestockPlan>(planner, prompt, p => p.Lines is not null, context, cancellationToken);
        if (plan is null)
        {
            // No valid plan means nothing reaches the reviewer or the order desk. The workflow ends here.
            await Member.SayAsync(context, planner, "I could not produce a valid plan, so nothing was drafted. A person needs to decide.", cancellationToken);
            return;
        }

        var round = file.Round + 1;
        await Member.SayAsync(context, planner, $"Plan, round {round}: {Describe(plan)}", cancellationToken);
        await context.SendMessageAsync(file with { Plan = plan, Review = null, Round = round }, cancellationToken: cancellationToken);
    }

    internal static string Describe(RestockPlan plan, bool withSummary = true) =>
        (plan.Lines is not { Count: > 0 } ? "no orders." : string.Join("; ", plan.Lines.Select(l => $"{l.Store} {l.Sku} x{l.Quantity}")) + ".")
        + (withSummary ? " " + plan.Summary : "");
}

// 3. Reviewer: runs the policy checks in code, then asks the model for a judgment.
// The model can send a plan back for any reason, but it cannot approve a plan that fails the policy.
sealed class ReviewerDesk(AIAgent reviewer, RestockPolicy policy) : Executor<RestockCase, RestockCase>("reviewer", declareCrossRunShareable: true)
{
    public override async ValueTask<RestockCase> HandleAsync(RestockCase file, IWorkflowContext context, CancellationToken cancellationToken = default)
    {
        var plan = file.Plan ?? throw new InvalidOperationException("The reviewer needs a plan.");
        var (checks, uncovered) = await policy.CheckAsync(plan, file.Request, cancellationToken);
        var failed = checks.Where(c => !c.Passed).ToList();

        var prompt = $"""
            Request: {file.Request}
            Plan: {JsonSerializer.Serialize(plan, JsonSerializerOptions.Web)}
            Policy checks (computed in code, authoritative):
            {string.Join("\n", checks.Select(c => $"- {c.Line.Store} {c.Line.Sku} x{c.Line.Quantity}: {(c.Passed ? "PASS" : "FAIL")}, {c.Reason}"))}
            Low-stock items with no open order in these stores (computed in code): {(uncovered.Count == 0 ? "none" : string.Join("; ", uncovered))}
            """;
        // No valid decision counts as "send it back": a broken answer can never approve anything.
        var decision = await Member.TryRunAsync<ReviewDecision>(reviewer, prompt, d => d.Feedback is not null, context, cancellationToken)
            ?? new ReviewDecision(false, "The review could not be completed. Propose the plan again.");

        var approved = decision.Approved && failed.Count == 0;
        var feedback = failed.Count == 0 ? decision.Feedback
            : string.Join(" ", failed.Select(c => c.Reason)) + (decision.Approved ? "" : " " + decision.Feedback);
        await Member.SayAsync(context, reviewer, $"{(approved ? "Approved" : "Changes requested")}. {feedback}", cancellationToken);

        // On approval the order desk gets the lines the policy checked, spelled the way the systems spell them.
        var checkedPlan = approved ? plan with { Lines = [.. checks.Select(c => c.Line)] } : plan;
        return file with { Plan = checkedPlan, Review = new Review(approved, feedback) };
    }
}

// 4. Order desk: plain code, no model. The only member that writes, and only on the approved edge.
// Just before each write it checks the open orders again: another conversation may have drafted the same item
// while this one was in review. Every line is reported, drafted or not.
sealed class OrderDesk(IToolboxClient toolbox) : Executor<RestockCase>("order-desk", declareCrossRunShareable: true)
{
    public override async ValueTask HandleAsync(RestockCase file, IWorkflowContext context, CancellationToken cancellationToken = default)
    {
        var lines = file.Plan?.Lines ?? [];
        if (lines.Count == 0)
        {
            await Member.SayAsync(context, "order-desk", "Nothing to draft.", cancellationToken);
            return;
        }

        var drafted = new List<string>();
        var notDrafted = new List<string>();
        foreach (var line in lines)
        {
            var label = $"{line.Store} {line.Sku} x{line.Quantity}";
            try
            {
                var open = (await RestockPolicy.OpenOrdersAsync(toolbox, line.Store, cancellationToken))
                    .FirstOrDefault(o => o.Sku.Equals(line.Sku, StringComparison.OrdinalIgnoreCase));
                if (open is not null)
                {
                    notDrafted.Add($"{label} ({open.Id} is already open)");
                    continue;
                }

                var result = await toolbox.CallAsync("orders___createRestockOrderDraft", new()
                {
                    ["body"] = new Dictionary<string, object?> { ["store"] = line.Store, ["sku"] = line.Sku, ["quantity"] = line.Quantity, ["note"] = Note(line.Reason) },
                }, cancellationToken);
                if (OrderId(result) is { } id) drafted.Add($"{id} ({label})");
                else notDrafted.Add($"{label} ({result.Trim().Trim('"')})");
            }
            catch (InvalidOperationException ex)
            {
                // A 409 from the orders API (an open order appeared after our check) lands here, already cleaned up.
                notDrafted.Add($"{label} ({ex.Message.Replace("orders___createRestockOrderDraft failed: ", "")})");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Anything else may carry addresses or headers: report the line, not the details.
                notDrafted.Add($"{label} (the orders tool did not answer: {ex.GetType().Name})");
            }
        }

        var report = (drafted.Count > 0 ? $"Drafted {string.Join(", ", drafted)}. Drafts are not sent to the supplier until a person approves them." : "Nothing was drafted.")
            + (notDrafted.Count > 0 ? $" Not drafted: {string.Join("; ", notDrafted)}." : "");
        await Member.SayAsync(context, "order-desk", report, cancellationToken);
    }

    // The orders API takes notes of up to 200 characters; the planner's reasons can be longer.
    internal static string Note(string? reason) =>
        reason is { Length: > 200 } ? reason[..197].TrimEnd() + "..." : reason ?? "";

    // The orders API answers a draft with the order as JSON, or an error as text.
    static string? OrderId(string result)
    {
        try
        {
            using var doc = JsonDocument.Parse(result);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("id", out var id) ? id.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

// 5. Escalation: the loop has a limit. After the last round, a person decides.
sealed class EscalationDesk() : Executor<RestockCase>("escalation", declareCrossRunShareable: true)
{
    public override ValueTask HandleAsync(RestockCase file, IWorkflowContext context, CancellationToken cancellationToken = default) =>
        Member.SayAsync(context, "escalation",
            $"No plan was approved after {file.Round} rounds, so nothing was drafted. Last plan: {(file.Plan is null ? "none." : PlannerDesk.Describe(file.Plan, withSummary: false))} " +
            $"Open points: {file.Review?.Feedback} A person needs to decide.", cancellationToken);
}

static class Member
{
    // Runs one team member with structured output. Its tool calls stream out of the workflow, so Agent Inspector
    // and the Playground show which member called what. The JSON answer stays inside; the desk reports in plain text.
    // Returns null if the member does not produce a valid T after one retry. The desks decide what that means.
    public static async Task<T?> TryRunAsync<T>(AIAgent agent, string prompt, Func<T, bool> isValid, IWorkflowContext context, CancellationToken cancellationToken)
        where T : class
    {
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            var text = await RunAsync(agent, attempt == 1 ? prompt : prompt + "\n\nAnswer only with JSON that matches the schema.", typeof(T), context, cancellationToken);
            try
            {
                if (JsonSerializer.Deserialize<T>(text, JsonSerializerOptions.Web) is { } value && isValid(value)) return value;
            }
            catch (JsonException)
            {
            }
        }
        return null;
    }

    static async Task<string> RunAsync(AIAgent agent, string prompt, Type schema, IWorkflowContext context, CancellationToken cancellationToken)
    {
        var options = new ChatClientAgentRunOptions(new ChatOptions { ResponseFormat = ChatResponseFormat.ForJsonSchema(schema) });
        var updates = new List<AgentResponseUpdate>();
        await foreach (var update in agent.RunStreamingAsync(prompt, options: options, cancellationToken: cancellationToken))
        {
            updates.Add(update);
            var toolContents = update.Contents.Where(c => c is FunctionCallContent or FunctionResultContent).ToList();
            if (toolContents.Count > 0)
                await context.YieldOutputAsync(new AgentResponseUpdate(update.Role, toolContents)
                {
                    AuthorName = agent.Name,
                    MessageId = update.MessageId,
                    CreatedAt = update.CreatedAt,
                }, cancellationToken);
        }
        return updates.ToAgentResponse().Text;
    }

    public static ValueTask SayAsync(IWorkflowContext context, AIAgent agent, string text, CancellationToken cancellationToken) =>
        SayAsync(context, agent.Name ?? agent.Id, text, cancellationToken);

    public static ValueTask SayAsync(IWorkflowContext context, string author, string text, CancellationToken cancellationToken) =>
        context.YieldOutputAsync(new AgentResponseUpdate(ChatRole.Assistant, $"**{author}:** {text}\n\n")
        {
            AuthorName = author,
            MessageId = Guid.NewGuid().ToString("N"),
            CreatedAt = DateTimeOffset.UtcNow,
        }, cancellationToken);
}
