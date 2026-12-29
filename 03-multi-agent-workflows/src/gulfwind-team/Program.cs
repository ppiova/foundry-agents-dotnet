// Gulfwind Outfitters planning team: three Microsoft Agent Framework agents in one workflow, hosted in Microsoft Foundry.
// Part 3: the Part 2 analyst becomes a team. An analyst, an inventory planner and a reviewer, plus an order desk in code.
// Hosting adapted from the C# hosted-agent samples in microsoft-foundry/foundry-samples (MIT), `workflows` in particular.

using Azure.AI.AgentServer.Core;
using Azure.AI.Projects;
using Azure.Identity;
using DotNetEnv;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Foundry.Hosting;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;

Env.NoClobber().TraversePath().Load();

var projectEndpoint = new Uri(Environment.GetEnvironmentVariable("FOUNDRY_PROJECT_ENDPOINT")
    ?? throw new InvalidOperationException("FOUNDRY_PROJECT_ENDPOINT is not set."));
var deployment = Environment.GetEnvironmentVariable("AZURE_AI_MODEL_DEPLOYMENT_NAME") ?? "gpt-6-luna";
var toolboxName = Environment.GetEnvironmentVariable("TOOLBOX_NAME") ?? "gulfwind-toolbox";

var credential = new DefaultAzureCredential();
var project = new AIProjectClient(projectEndpoint, credential);
var sales = SalesData.Load(Path.Combine(AppContext.BaseDirectory, "data", "sales.csv"));

// The same Foundry Toolbox as Part 2. Each member gets its own slice of it.
var toolbox = await Toolbox.ConnectAsync(projectEndpoint, toolboxName, credential);

// 1. The team: three agents, each with a narrow job and only the tools that job needs.
// The analyst keeps every read-only tool from Part 2. Nobody but the order desk can create a draft.
AIAgent analyst = project.AsAIAgent(
    model: deployment,
    name: "analyst",
    description: "Answers sales and stock questions with numbers from the tools.",
    instructions: """
        You are the sales analyst of Gulfwind Outfitters, a fictional Gulf Coast retailer.
        Always call the tools to get numbers. Never estimate or invent figures.
        For sales, report revenue, gross profit and gross margin, and name the leaders.
        For stock, use the inventory tools. Weeks of cover is per category and store: use WeeksOfCover, never divide yourself.
        For orders on the way, use the orders tools. For product questions, search the product guides and name the guide you used.
        If the user asks for a restock plan or restock orders, do not plan them yourself: list the low-stock items
        in the stores asked about, with units on hand and the category's weeks of cover, so the inventory planner can take over.
        You only do commercial and operations analysis. If asked about product safety or effectiveness,
        say that sales data cannot answer that and point to the product label.
        Keep the answer short. Write plain sentences: no em dashes.
        """,
    tools:
    [
        AIFunctionFactory.Create(sales.ListDimensions),
        AIFunctionFactory.Create(sales.Summarize),
        AIFunctionFactory.Create(new CategoryCover(sales, toolbox).WeeksOfCover),
        .. toolbox.Select("inventory___list_products", "inventory___get_stock", "inventory___list_low_stock",
                          "orders___listRestockOrders", "orders___getRestockOrder", "product_guides"),
    ]);

AIAgent planner = project.AsAIAgent(
    model: deployment,
    name: "planner",
    description: "Turns low stock into restock order lines.",
    instructions: """
        You are the inventory planner of Gulfwind Outfitters. Propose restock order lines for the request.
        Check stock and the existing restock orders with the tools before you propose anything.
        Skip any store and SKU that already has an open order (draft, approved or shipped).
        Size each line from the suggested reorder quantity and the analyst's findings.
        You cannot place orders: you only propose them for review. Write plain sentences: no em dashes.
        """,
    tools: toolbox.Select("inventory___list_products", "inventory___get_stock", "inventory___list_low_stock", "orders___listRestockOrders"));

AIAgent reviewer = project.AsAIAgent(
    model: deployment,
    name: "reviewer",
    description: "Reviews restock plans before anything is drafted.",
    instructions: """
        You are the restock reviewer of Gulfwind Outfitters. You review a plan before the order desk drafts it.
        The policy checks you receive are computed in code and are authoritative: never approve a plan with a failed check.
        Also send the plan back if a line has no clear reason, or if it leaves out an item that the request asked about
        and that is on the list of low-stock items with no open order. Never ask to add an item that is not on that list.
        The policy wins over the request: never ask the planner to go above it. If the request needs more than the policy
        allows, approve what the policy allows and say that the rest needs a buyer's sign-off.
        When you send it back, say exactly what to change. When you approve, give a one-line note without the word "approved". Be brief.
        Write plain sentences: no em dashes.
        """);

// 2. The workflow (Team.cs): the graph, the loop limit and the write are code. The model does the judgment.
var workflow = TeamWorkflow.Build(analyst, planner, reviewer, toolbox);
Console.WriteLine(workflow.ToMermaidString());

// 3. The same three hosting lines as Parts 1 and 2. Callers see one agent; behind it works a team.
AIAgent team = workflow.AsAIAgent(
    id: "gulfwind-team",
    name: "gulfwind-team",
    description: "Gulfwind Outfitters planning team: analyst, inventory planner and reviewer.",
    includeExceptionDetails: false);   // callers get a generic error message, never exception text

var builder = AgentHost.CreateBuilder(args);
builder.Services.AddFoundryResponses(team);
builder.RegisterProtocol("responses", endpoints => endpoints.MapFoundryResponses());

var app = builder.Build();
app.Run();
await toolbox.DisposeAsync();
