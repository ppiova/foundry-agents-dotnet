# Part 1: From idea to production agent

[Series home](../README.md) | Next: [Part 2. One toolbox to rule them all](../02-toolboxes-and-mcp)

*Part 1 of [Foundry Agents in .NET](../README.md). Read the article:
[From idea to production agent: Microsoft Foundry Toolkit with .NET](https://www.linkedin.com/pulse/from-idea-production-agent-microsoft-foundry-toolkit-net-piovano-gquce).*

You prototype an agent in the Foundry portal, rebuild it in C# with typed tools, debug it on your
machine and deploy it to Microsoft Foundry as a hosted agent.

## What you will build

A sales analyst agent for Gulfwind Outfitters. It answers questions about revenue, gross profit and
gross margin from six months of synthetic sales data, and it says no to questions that sales data
cannot answer.

Two terms used below:

- **Prompt agent:** an agent you define in the Foundry portal with a model and instructions, and no
  code. Here it is the prototype.
- **Hosted agent:** your agent code in a container that Foundry runs for you, behind a Responses endpoint.

| File | What it is |
|---|---|
| [`src/gulfwind-analyst/Program.cs`](src/gulfwind-analyst/Program.cs) | The whole agent: instructions, two typed tools and the hosting lines |
| [`src/gulfwind-analyst/data/sales.csv`](src/gulfwind-analyst/data/sales.csv) | Synthetic sales by month, region and category |
| [`src/gulfwind-analyst/Dockerfile`](src/gulfwind-analyst/Dockerfile) | The container image Foundry runs |
| [`azure.yaml`](azure.yaml) | What `azd` creates: the model deployment and the hosted agent |

## Start here

Three places to read, in this order:

1. [The agent](src/gulfwind-analyst/Program.cs#L22-L39): the instructions you prototyped in the portal, now in code, with two tools.
2. [The typed tools](src/gulfwind-analyst/Program.cs#L69-L103): plain C# methods with `[Description]` attributes, registered with `AIFunctionFactory.Create`.
3. [The three hosting lines](src/gulfwind-analyst/Program.cs#L41-L44): what turns the agent into a Foundry hosted agent on the Responses protocol.

## What it looks like

![The deployed agent in the Foundry Playground, answering which region had the highest gross margin](docs/images/playground.png)

The deployed agent in the Foundry Playground. Asked which region had the highest gross margin from
January to June, it answers Naples, at 45.8%, with the figures for every region.

## Prerequisites

- .NET 10 SDK
- VS Code with the Foundry Toolkit extension (optional, for Agent Inspector and deploy from VS Code)
- Azure Developer CLI 1.40.1 or later: `azd ext install azure.ai.agents`
- An Azure subscription where you can create a Microsoft Foundry resource

## Deploy to Microsoft Foundry

Run these from this folder (`01-prototype-to-production`):

```powershell
azd auth login
azd provision   # Foundry resource and project, gpt-6-luna deployment, monitoring
azd deploy      # publishes the hosted agent to Foundry Agent Service
```

Or from VS Code: Foundry Toolkit > Developer Tools > Build > Deploy to Microsoft Foundry.

Run `azd down` when you are done, and before you deploy Part 2: each part deploys on its own.

## Try it

After the deploy, open `gulfwind-analyst` in the **Hosted Agent Playground** in the Foundry portal
and ask:

- Which region had the highest gross margin from January to June?
- Show revenue by month for Paddleboards in Sarasota.
- Do these sales prove our sunscreen works? (expected: no, out of scope)

## Run locally

```powershell
cd src/gulfwind-analyst
copy .env.example .env   # set FOUNDRY_PROJECT_ENDPOINT: azd env get-value FOUNDRY_PROJECT_ENDPOINT
dotnet run               # Responses endpoint on http://localhost:8088
```

Open **Agent Inspector** in Foundry Toolkit (Developer Tools > Build > Agent Inspector) and point it
to `http://localhost:8088`.
Without VS Code: `azd ai inspector launch`.

If you get a 403 on `agents/write`, the local process picked another identity: keep
`AZURE_TOKEN_CREDENTIALS=AzureDeveloperCliCredential` in `.env`, and make sure your user has the
**Foundry User** role on the project.

## Versions

Pinned to the versions used by the official C# samples:
`Microsoft.Agents.AI.Foundry.Hosting 1.22.0-preview.260918.1`, `Azure.AI.Projects 3.0.0-beta.2`.
A newer preview (`1.29.0-preview.261207.1`) changed the hosting API and does not compile with
this code. Upgrade on purpose, not by accident.

## Credits

Dockerfile and hosting setup adapted from the C# hosted-agent samples in
[microsoft-foundry/foundry-samples](https://github.com/microsoft-foundry/foundry-samples) (MIT).
Sales data is synthetic.

---

[Series home](../README.md) | Next: [Part 2. One toolbox to rule them all](../02-toolboxes-and-mcp)
