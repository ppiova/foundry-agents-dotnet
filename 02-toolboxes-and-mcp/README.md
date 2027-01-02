# Part 2: One toolbox to rule them all

[Previous: Part 1. From idea to production agent](../01-prototype-to-production) | [Series home](../README.md) | Next: [Part 3. Agents that work as a team](../03-multi-agent-workflows)

*Part 2 of [Foundry Agents in .NET](../README.md). Read the article:
[One toolbox to rule them all: Foundry Toolboxes and MCP with .NET](https://www.linkedin.com/pulse/one-toolbox-rule-them-all-foundry-toolboxes-mcp-net-pablo-piovano-o2lzc/).*

The analyst from Part 1 gets governed tools: an inventory MCP server in C#, an orders API and
product knowledge, all behind one Foundry Toolbox. This folder is the complete app: the Part 1 agent
plus what is new.

## What you will build

Three terms used below:

- **Hosted agent:** your agent code in a container that Foundry runs for you, behind a Responses endpoint.
- **Foundry Toolbox:** a named, versioned set of tools in a Foundry project. An agent reaches all of
  them through one MCP endpoint.
- **MCP (Model Context Protocol):** an open standard for exposing tools to agents.

![The gulfwind-analyst agent uses local sales tools and one Foundry Toolbox with an MCP server, an OpenAPI API and file search](docs/images/architecture.png)

| Folder | What it is |
|---|---|
| [`src/gulfwind-analyst`](src/gulfwind-analyst) | The hosted agent. Sales tools stay in-process; `AddFoundryToolboxes` adds the toolbox tools |
| [`src/gulfwind-inventory-mcp`](src/gulfwind-inventory-mcp) | Remote MCP server built with the official MCP C# SDK: products, stock and low-stock alerts |
| [`src/gulfwind-orders-api`](src/gulfwind-orders-api) | ASP.NET Core minimal API with a built-in OpenAPI document: list, get and draft restock orders |
| [`knowledge/`](knowledge) | Synthetic product guides, indexed in a vector store for the `file_search` tool |
| [`scripts/setup-toolbox.ps1`](scripts/setup-toolbox.ps1) | Creates the vector store, the Foundry connections that hold the API keys, and a new toolbox version |
| [`infra/tools/`](infra/tools) | Bicep for the tools layer: Azure Container Apps and a container registry |

The agent code has no tool URLs and no keys. It names a toolbox:

```csharp
builder.Services.AddFoundryToolboxes(credential, toolboxName);   // "gulfwind-toolbox", from TOOLBOX_NAME
```

At startup the host lists the toolbox's tools through one MCP endpoint, and Foundry runs every call
with the credential stored in a project connection.

## Start here

Four places to read, in this order:

1. [The one line in the agent](src/gulfwind-analyst/Program.cs#L55): the agent names a toolbox, next to its local sales tools.
2. [The toolbox definition](scripts/setup-toolbox.ps1#L65-L91): three tool types (MCP, OpenAPI, file search) behind one endpoint, with an allow list.
3. [The MCP server in C#](src/gulfwind-inventory-mcp/Program.cs#L37-L50): tools are plain methods with `[McpServerTool]` and descriptions.
4. [The rules for the one write](src/gulfwind-orders-api/Program.cs#L79-L98): drafts only, known stores and SKUs, and a `409` for a duplicate order.

The [LinkedIn article](https://www.linkedin.com/pulse/one-toolbox-rule-them-all-foundry-toolboxes-mcp-net-pablo-piovano-o2lzc/) walks through the same steps with screenshots and results.

## What it looks like

![Agent Inspector: one question, four tool calls and the answer](docs/images/agent-inspector.png)

One question in Agent Inspector, against the agent running locally. The agent calls its own sales
tools (`ListDimensions`, `Summarize`, `WeeksOfCover`) and one toolbox tool (`inventory___get_stock`),
then answers: Sarasota has about 0.6 weeks of paddleboard stock left.

## Prerequisites

- .NET 10 SDK
- Azure Developer CLI 1.40.1 or later, with the `azure.ai.agents`, `azure.ai.connections` and `azure.ai.toolboxes` extensions
  (`azd ext install <name>`)
- PowerShell 7
- VS Code with the Foundry Toolkit extension, for Agent Inspector (without VS Code, `azd ai inspector launch`)
- An Azure subscription where you can create a Microsoft Foundry resource and Azure Container Apps

## Deploy to Microsoft Foundry

Run these from this folder (`02-toolboxes-and-mcp`):

```powershell
azd auth login
azd provision                            # Foundry project and model, plus Container Apps for the tools
azd deploy inventory-mcp                 # C# MCP server
azd deploy orders-api                    # C# REST API with OpenAPI
./scripts/setup-toolbox.ps1              # vector store, connections, toolbox version (publishes it as default)
azd deploy gulfwind-analyst              # the hosted agent
```

Create the toolbox before you run the agent. If the host cannot list the toolbox's tools (a source
is down, a key is wrong, the toolbox does not exist), the agent still starts, but without any
toolbox tools: the startup log shows "could not be enumerated at startup" instead of
`discovered 7 tool(s)`. Run `setup-toolbox.ps1` again after you change a tool: it
creates a new immutable version and makes it the default, with no agent redeploy.

The inventory server keeps one warm replica (0.25 vCPU, 0.5 GiB), because the agent waits for its tool
list at startup. The orders API scales to zero when idle, so its first call takes longer and draft orders
reset to the sample data. Between demos you pay a few dollars a month for the warm replica, plus the
container registry. Run `azd down` when you are done.

## Try it

After the deploy, open `gulfwind-analyst` in the Foundry portal (**Agents**, then the **Playground**
tab) and ask:

- Which stores are running low on stock?
- How many weeks of paddleboard stock does Sarasota have left at the June sales rate?
- Draft restock orders for the low-stock items in Naples and Sarasota.
- Which paddleboard should a first-time paddler buy, and does Tampa have it in stock?
- Do these sales prove our sunscreen works? (expected: no, out of scope)

Orders live in memory: restart the orders API to reset the drafts.

## Run locally

```powershell
cd src/gulfwind-analyst
copy .env.example .env   # set FOUNDRY_PROJECT_ENDPOINT
dotnet run               # Responses endpoint on http://localhost:8088
```

The local agent uses the same toolbox in Foundry, so deploy the tools and run `setup-toolbox.ps1`
first. Open **Agent Inspector** in Foundry Toolkit and point it to `http://localhost:8088`. Without VS Code: `azd ai inspector launch`.

To work on the MCP server by itself:

```powershell
cd src/gulfwind-inventory-mcp
$env:API_KEY = "dev-key"; dotnet run    # MCP endpoint on http://localhost:5000/mcp, send header x-api-key
```

If you get a 403 on `agents/write`, the local process picked another identity: keep
`AZURE_TOKEN_CREDENTIALS=AzureDeveloperCliCredential` in `.env`, and make sure your user has the
**Foundry User** role on the project.

## Notes

What I hit while building this. The article tells the full story.

- **File search shape.** Put `vector_store_ids` at the top level of the `file_search` tool. The
  nested `file_search.vector_store_ids` shape is accepted and stored, but calls then fail with
  `Missing/Empty required meta parameter 'vector_store_ids'`.
- **One source down, whole toolbox down.** The toolbox lists its tools all or nothing: if one
  source fails, the agent gets none of the toolbox tools, the healthy ones included.
- **Writes.** Every tool here uses `require_approval = 'never'`. In my tests, `'always'` was stored
  but did not stop calls through the toolbox endpoint. The rules for the one write live in
  the orders API instead: it only creates drafts, accepts known stores and SKUs, and returns `409`
  if an open order already exists for the same store and SKU. Human approval comes in Part 4.
- **Token budget.** Every OpenAPI tool result echoes the tool configuration, spec included, in
  `_meta`. The setup script trims the spec. A question uses about 7.6K tokens, so with the default
  deployment capacity (10K tokens per minute) the second question in a row can hit the rate limit:
  raise `capacity` in `azure.yaml` if you see `Model deployment rate limit exceeded`.
- **Tool names.** The toolbox prefixes tools by source: `inventory___get_stock`,
  `orders___createRestockOrderDraft`, `product_guides`.

## Versions

Pinned to the versions used by the official C# samples:
`Microsoft.Agents.AI.Foundry.Hosting 1.22.0-preview.260918.1`, `Azure.AI.Projects 3.0.0-beta.2`.
The latest preview (`1.29.0-preview.261207.1`) changed the hosting API and does not compile with
this code. Upgrade on purpose, not by accident. The tools use `ModelContextProtocol.AspNetCore 2.4.1`
and `Microsoft.AspNetCore.OpenApi 10.0.16`.

## Credits

Dockerfile, hosting and toolbox setup adapted from the C# hosted-agent samples in
[microsoft-foundry/foundry-samples](https://github.com/microsoft-foundry/foundry-samples) (MIT):
`local-tools`, `foundry-toolbox-server-side` and `toolbox-auth-paths`. Sales, inventory, orders and
product guides are synthetic.

---

[Previous: Part 1. From idea to production agent](../01-prototype-to-production) | [Series home](../README.md) | Next: [Part 3. Agents that work as a team](../03-multi-agent-workflows)
