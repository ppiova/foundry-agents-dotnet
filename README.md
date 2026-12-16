# Foundry Agents in .NET

![Foundry Agents in .NET: a C# agent with Microsoft Agent Framework, Agent Inspector and azd](docs/images/banner.jpg)

*Community project by Pablo Piovano, Microsoft MVP. Not an official Microsoft repository.*

A C# sales and operations analyst agent for **Gulfwind Outfitters**, a fictional Gulf Coast retailer,
built with Microsoft Agent Framework and hosted in Microsoft Foundry. The same agent grows across a
four-part series. Each part has a git tag, so you can check out the code exactly as it was shown.

| Part | Article | Tag | What the agent gains |
|---|---|---|---|
| 1. From idea to production agent | [Read on LinkedIn](https://www.linkedin.com/pulse/from-idea-production-agent-microsoft-foundry-toolkit-net-piovano-gquce) | `part-1` | Prompt agent prototype, then a C# hosted agent with typed tools, debugged locally and deployed |
| 2. One toolbox to rule them all | [Read on LinkedIn](https://www.linkedin.com/pulse/one-toolbox-rule-them-all-foundry-toolboxes-mcp-net-pablo-piovano-o2lzc/) | `part-2` | Governed tools: an inventory MCP server in C#, an orders API and product knowledge in a Foundry Toolbox |
| 3. Multi-agent workflows | Coming soon | `part-3` | A team of agents: analyst, inventory planner and reviewer |
| 4. Ship it where people work | Coming soon | `part-4` | Published to Teams and Microsoft 365 Copilot, with human approval |

To get the code as it was in Part 2:

```powershell
git clone https://github.com/ppiova/foundry-agents-dotnet
cd foundry-agents-dotnet
git checkout part-2
```

## What is in Part 2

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

## Prerequisites

- .NET 10 SDK
- Azure Developer CLI 1.40.1 or later, with the `azure.ai.agents`, `azure.ai.connections` and `azure.ai.toolboxes` extensions
  (`azd ext install <name>`)
- PowerShell 7
- VS Code with the Foundry Toolkit extension, for Agent Inspector (without VS Code, `azd ai inspector launch`)
- An Azure subscription where you can create a Microsoft Foundry resource and Azure Container Apps

## Deploy to Microsoft Foundry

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

The two tool services run one warm replica each (0.25 vCPU, 0.5 GiB), so the demo costs a few dollars
a month plus the container registry. Run `azd down` when you are done.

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

Try:

- Which stores are running low on stock?
- How many weeks of paddleboard stock does Sarasota have left at the June sales rate?
- Draft restock orders for the low-stock items in Naples and Sarasota.
- Which paddleboard should a first-time paddler buy, and does Tampa have it in stock?
- Do these sales prove our sunscreen works? (expected: no, out of scope)

Orders live in memory: restart the orders API to reset the drafts.

## Toolbox notes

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
  deployment capacity (10K tokens per minute) the second question in a row can hit the rate limit: raise `capacity` in `azure.yaml`
  if you see `Model deployment rate limit exceeded`.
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

## License

MIT
