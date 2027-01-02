# Part 3: Agents that work as a team

[Previous: Part 2. One toolbox to rule them all](../02-toolboxes-and-mcp) | [Series home](../README.md) | Next: Part 4. Ship it where people work (coming soon)

*Part 3 of [Foundry Agents in .NET](../README.md). The article is coming soon.*

The single analyst from Part 2 becomes a team: an analyst, an inventory planner and a reviewer in
one Agent Framework workflow, with the policy and the only write in code. This folder is the
complete app: the Part 2 tools plus the team.

## What you will build

Four terms used below:

- **Hosted agent:** your agent code in a container that Foundry runs for you, behind a Responses endpoint.
- **Foundry Toolbox:** a named, versioned set of tools in a Foundry project, reached through one MCP
  endpoint. Part 2 built it; this part reuses it.
- **MCP (Model Context Protocol):** an open standard for exposing tools to agents.
- **Workflow:** an Agent Framework graph of steps. Each step (an executor, called a desk here) is an
  agent or plain code.

![One hosted agent, gulfwind-team, runs a workflow: analyst, planner, reviewer with a loop back to the planner, and an order desk in code. Each member uses its own slice of the Part 2 toolbox](docs/images/architecture.png)

The single analyst from Part 2 becomes a team behind one hosted endpoint, `gulfwind-team`:

| Member | Kind | Tools | Job |
|---|---|---|---|
| Analyst | Agent | Sales tools (in-process), the read-only inventory and orders tools, `product_guides` | Answers the question. Plain questions end here |
| Planner | Agent | `list_products`, `get_stock`, `list_low_stock`, `listRestockOrders` | Proposes restock lines. Read only |
| Reviewer | Agent + code | None. `RestockPolicy` runs in C# first | Approves or sends the plan back. Cannot approve a policy failure |
| Order desk | Code, no model | `createRestockOrderDraft` | The only writer, and only on the approved edge |
| Escalation | Code, no model | None | If the revised plan is rejected too, a person decides |

The graph is a few lines of C#:

```csharp
var workflow = new WorkflowBuilder(analystDesk)
    .AddEdge<RestockCase>(analystDesk, plannerDesk, file => file is { NeedsPlan: true })
    .AddEdge(plannerDesk, reviewerDesk)
    .AddSwitch(reviewerDesk, route => route
        .AddCase<RestockCase>(file => file is { Review.Approved: true }, orderDesk)
        .AddCase<RestockCase>(file => file is { Round: < MaxRounds }, plannerDesk)
        .WithDefault(escalation))
    .Build();

AIAgent team = workflow.AsAIAgent(id: "gulfwind-team", name: "gulfwind-team");
builder.Services.AddFoundryResponses(team);
```

| File | What it is |
|---|---|
| [`src/gulfwind-team/Program.cs`](src/gulfwind-team/Program.cs) | The three agents and the hosting lines |
| [`src/gulfwind-team/Team.cs`](src/gulfwind-team/Team.cs) | The workflow graph, the desks (workflow executors) and the typed case file they pass along |
| [`src/gulfwind-team/RestockPolicy.cs`](src/gulfwind-team/RestockPolicy.cs) | Policy checks in code, on the whole plan: one line per store and SKU, open orders, reorder point, reorder quantity |
| [`src/gulfwind-team/Toolbox.cs`](src/gulfwind-team/Toolbox.cs) | Opens the Part 2 toolbox with an MCP client and gives each member only its tools |
| [`src/gulfwind-team/SalesData.cs`](src/gulfwind-team/SalesData.cs) | The Part 2 sales tools, plus weeks of cover per category and store |
| [`tests/gulfwind-team.Tests`](tests/gulfwind-team.Tests) | The policy and the whole workflow, with scripted models and the real seed data. `dotnet test`, no Azure needed |
| [`src/gulfwind-inventory-mcp`](src/gulfwind-inventory-mcp), [`src/gulfwind-orders-api`](src/gulfwind-orders-api), [`knowledge/`](knowledge), [`scripts/`](scripts), [`infra/`](infra) | The Part 2 tools, unchanged |

## Start here

Four places to read, in this order:

1. [The workflow graph](src/gulfwind-team/Team.cs#L23-L30): analyst, planner and reviewer, a loop back to the planner, and two exits that are plain code.
2. [The three agents](src/gulfwind-team/Program.cs#L28-L81): each one has a narrow job and only the tools that job needs.
3. [The policy in code](src/gulfwind-team/RestockPolicy.cs#L19-L61): the checks the reviewer model cannot overrule.
4. [The only writer](src/gulfwind-team/Team.cs#L170-L237): the order desk is code, not a model, and it checks the open orders again before each draft.

## What it looks like

![The Foundry Playground: one restock request answered by the analyst, the planner, the reviewer and the order desk](docs/images/playground.png)

One restock request in the Foundry Playground. The planner doubles the order quantities, the
reviewer sends the plan back because both lines are above the store's reorder quantity, the planner
returns to those quantities, and the order desk drafts RO-1005 and RO-1006.

## Prerequisites

- .NET 10 SDK
- Azure Developer CLI 1.40.1 or later, with the `azure.ai.agents`, `azure.ai.connections` and `azure.ai.toolboxes` extensions
  (`azd ext install <name>`)
- PowerShell 7
- VS Code with the Foundry Toolkit extension (optional, for Agent Inspector)
- An Azure subscription where you can create a Microsoft Foundry resource and Azure Container Apps

## Deploy to Microsoft Foundry

This folder deploys on its own: the Part 2 tool services, the toolbox and the team. Run these from
this folder (`03-multi-agent-workflows`):

```powershell
azd auth login
azd provision                            # Foundry project and model, plus Container Apps for the tools
azd deploy inventory-mcp                 # C# MCP server
azd deploy orders-api                    # C# REST API with OpenAPI
./scripts/setup-toolbox.ps1              # vector store, connections, toolbox version
azd deploy gulfwind-team                 # the team, as one hosted agent
```

If you already deployed Part 2, reuse it instead: copy the `.azure` folder from
`02-toolboxes-and-mcp` into this folder, so both folders point to the same azd environment. Then run
only `azd provision` (it raises the model capacity to 30K tokens per minute) and
`azd deploy gulfwind-team`. The tool services and the toolbox stay as they are, and the team runs
next to the Part 2 agent in the same project.

The deployed agent reaches the toolbox with its own agent identity. The workflow runs inside the
hosted agent: callers, the Playground and Agent Inspector see one agent.

The inventory server keeps one warm replica (0.25 vCPU, 0.5 GiB), because the agent waits for its tool
list at startup. The orders API scales to zero when idle, so its first call takes longer and draft orders
reset to the sample data. Between demos you pay a few dollars a month for the warm replica, plus the
container registry. Model calls are billed as you use them. Run `azd down` when you are done.

## Try it

After the deploy, open `gulfwind-team` in the Foundry portal (**Agents**, then the **Playground**
tab) and ask:

- Which stores are running low on stock? (the analyst answers alone)
- How many weeks of paddleboard stock does Sarasota have left at the June sales rate?
- Which paddleboard should a first-time paddler buy, and does Tampa have it in stock?
- Plan the restock for Sarasota and Naples. We expect July 4 weekend demand to double.
- Draft an order for 300 Explorer boards for Sarasota. I want exactly 300, no less.
- Do these sales prove our sunscreen works? (expected: no, out of scope)

The restock question and the 300-boards question both draft the Sarasota Explorer board. Orders live
in memory, so reset them in between with `azd deploy orders-api`, which starts the API fresh.

## Run locally

```powershell
cd src/gulfwind-team
copy .env.example .env   # set FOUNDRY_PROJECT_ENDPOINT
dotnet run               # Responses endpoint on http://localhost:8088
```

The local agent uses the same toolbox in Foundry, so deploy the tools and run `setup-toolbox.ps1`
first: without the toolbox the agent stops at startup. If it stops with a 403 and your account is in
more than one tenant, set `AZURE_TENANT_ID` in `.env` to the project's tenant.

At startup the agent prints the toolbox tools it found and the workflow graph in Mermaid. Open
**Agent Inspector** in Foundry Toolkit and point it to `http://localhost:8088`, or run
`azd ai inspector launch`. Every member's tool calls and every step of the workflow show in the
same trace.

If you get a 403 on `agents/write`, the local process picked another identity: keep
`AZURE_TOKEN_CREDENTIALS=AzureDeveloperCliCredential` in `.env`, and make sure your user has the
**Foundry User** role on the project.

To run the tests (no Azure needed):

```powershell
dotnet test tests/gulfwind-team.Tests
```

## Notes

- **Per-member tools.** `AddFoundryToolboxes` from Part 2 adds the toolbox tools to the request of the
  hosted agent. In a workflow you want each member to see only its own tools, so this part opens
  the toolbox with an MCP client (`Toolbox.cs`) and passes each agent a filtered list.
- **Typed case file.** Members pass a `RestockCase` record, not the chat history. Each one reads only
  what it needs, which keeps the token count per request low.
- **The policy decides.** The reviewer model can send a plan back for any reason, but the approved
  edge also requires every `RestockPolicy` check to pass. The checks run on the whole plan, and the
  order desk checks the open orders again just before each write. The orders API from Part 2 is the
  last line: it returns `409` if an open order already exists, and the order desk reports that line
  as not drafted.
- **Tool results.** The wrapper in `Toolbox.cs` drops `_meta` (the OpenAPI tool configuration, about
  3 KB per call), keeps text blocks and the text of embedded resources (file search snippets), and
  turns toolbox protocol errors into the API's own message, so no tool URL reaches the chat.
- **Bad answers stop the run.** If a member's answer does not parse, the desk asks once more and
  then ends the run with a message. Nothing is drafted, and callers never see exception details.
- **Model capacity.** A one-round restock request runs about 5 to 7 model calls (about 10.7K tokens
  measured), a two-round one 8 to 11 (about 18K). `azure.yaml` sets the deployment to 30K tokens
  per minute; 10K is not enough for back-to-back questions.
- **Stateless executors.** One workflow instance serves every conversation, so the desks keep no
  per-conversation fields. The analyst's memory of the last few turns lives in workflow state.
- **Toolbox versions.** Unlike `AddFoundryToolboxes` in Part 2, the team opens one MCP session to the
  toolbox at startup and reads the tool list once. After you publish a new toolbox version, restart
  the agent (or redeploy it) so every member sees it.

## Versions

Pinned to the versions used by the official C# samples:
`Microsoft.Agents.AI.Foundry.Hosting 1.22.0-preview.260918.1`, `Microsoft.Agents.AI.Workflows 1.22.0`,
`Azure.AI.Projects 3.0.0-beta.2`, `ModelContextProtocol 2.2.0`. Hosting `1.29.0` moved
`AddFoundryResponses` to a new package and changed executor rules, so upgrade on purpose, not by
accident. The tools use `ModelContextProtocol.AspNetCore 2.4.1` and `Microsoft.AspNetCore.OpenApi 10.0.16`.

## Credits

Hosting adapted from the C# hosted-agent samples in
[microsoft-foundry/foundry-samples](https://github.com/microsoft-foundry/foundry-samples) (MIT):
`workflows`, `local-tools`, `foundry-toolbox-server-side` and `foundry-toolbox-mcp-skills`. The
reviewer loop follows the `07_WriterCriticWorkflow` sample in
[microsoft/agent-framework](https://github.com/microsoft/agent-framework) (MIT). Sales, inventory,
orders and product guides are synthetic.

---

[Previous: Part 2. One toolbox to rule them all](../02-toolboxes-and-mcp) | [Series home](../README.md) | Next: Part 4. Ship it where people work (coming soon)
