# Foundry Agents in .NET

![Foundry Agents in .NET: a C# agent with Microsoft Agent Framework, Agent Inspector and azd](docs/images/banner.jpg)

*Community project by Pablo Piovano, Microsoft MVP. Not an official Microsoft repository.*

A C# sales analyst agent for **Gulfwind Outfitters**, a fictional Gulf Coast retailer, built with
Microsoft Agent Framework and hosted in Microsoft Foundry. The same agent grows across a four-part
series. Each part has a git tag, so you can check out the code exactly as it was shown.

| Part | Article | Tag | What the agent gains |
|---|---|---|---|
| 1. From idea to production agent | [Read on LinkedIn](https://www.linkedin.com/pulse/from-idea-production-agent-microsoft-foundry-toolkit-net-piovano-gquce) | `part-1` | Prompt agent prototype, then a C# hosted agent with typed tools, debugged locally and deployed |
| 2. One toolbox to rule them all | Coming Dec 17 | `part-2` | Governed tools: an inventory MCP server in C#, an orders API and product knowledge in a Foundry Toolbox |
| 3. Multi-agent workflows | Coming soon | `part-3` | A team of agents: analyst, inventory planner and reviewer |
| 4. Ship it where people work | Coming soon | `part-4` | Published to Teams and Microsoft 365 Copilot, with human approval |

![Agent Inspector connected to the local agent](docs/images/agent-inspector.png)

## Prerequisites

- .NET 10 SDK
- VS Code with the Foundry Toolkit extension (optional, for Agent Inspector and deploy from VS Code)
- Azure Developer CLI 1.40.1 or later: `azd ext install azure.ai.agents`
- An Azure subscription where you can create a Microsoft Foundry resource

## Deploy to Microsoft Foundry

```powershell
azd auth login
azd provision   # Foundry resource and project, gpt-6-luna deployment, monitoring
azd deploy      # publishes the hosted agent to Foundry Agent Service
```

Or from VS Code: Foundry Toolkit > Developer Tools > Build > Deploy to Microsoft Foundry.
Then try it in the **Hosted Agent Playground** in the Foundry portal.

## Run locally

```powershell
cd src/gulfwind-analyst
copy .env.example .env   # set FOUNDRY_PROJECT_ENDPOINT
dotnet run               # Responses endpoint on http://localhost:8088
```

Open **Agent Inspector** in Foundry Toolkit (Developer Tools > Build > Agent Inspector) and point it
to `http://localhost:8088`, or press F5 with "Debug Local Agent HTTP Server".
Without VS Code: `azd ai inspector launch`.

If you get a 403 on `agents/write`, the local process picked another identity: keep
`AZURE_TOKEN_CREDENTIALS=AzureDeveloperCliCredential` in `.env`, and make sure your user has the
**Foundry User** role on the project.

Try:

- Which region had the highest gross margin from January to June?
- Show revenue by month for Paddleboards in Sarasota.
- Do these sales prove our sunscreen works? (expected: no, out of scope)

## Versions

Pinned to the versions used by the official C# samples:
`Microsoft.Agents.AI.Foundry.Hosting 1.22.0-preview.260918.1`, `Azure.AI.Projects 3.0.0-beta.2`.
The latest preview (`1.29.0-preview.261207.1`) changed the hosting API and does not compile with
this code. Upgrade on purpose, not by accident.

## Credits

Dockerfile and hosting setup adapted from the C# hosted-agent samples in
[microsoft-foundry/foundry-samples](https://github.com/microsoft-foundry/foundry-samples) (MIT).
Sales data is synthetic.

## License

MIT
