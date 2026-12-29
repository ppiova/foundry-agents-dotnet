# Foundry Agents in .NET

![Foundry Agents in .NET: a C# agent with Microsoft Agent Framework, Agent Inspector and azd](docs/images/banner.jpg)

*Community project by Pablo Piovano, Microsoft MVP. Not an official Microsoft repository.*

[![build](https://github.com/ppiova/foundry-agents-dotnet/actions/workflows/build.yml/badge.svg)](https://github.com/ppiova/foundry-agents-dotnet/actions/workflows/build.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)
![Parts published: 3 of 4](https://img.shields.io/badge/parts%20published-3%20of%204-2ea44f)

## A hands-on series: one AI agent in C#, from prototype to a team your coworkers can use

Four parts. Each one adds a capability to the same agent: a sales and operations analyst for
**Gulfwind Outfitters**, a fictional Gulf Coast retailer. You build it with Microsoft Agent Framework,
run it on your machine and host it in Microsoft Foundry.

Every part is a folder with a complete, working app and its own README. Start at Part 1 and follow
them in order, or jump to the part you need.

## Parts

| # | Part | What you build | Code | Article |
|---|---|---|---|---|
| 01 | From idea to production agent | A prompt agent prototype, then a C# hosted agent with typed tools, debugged locally and deployed | [01-prototype-to-production](01-prototype-to-production) | [Read](https://www.linkedin.com/pulse/from-idea-production-agent-microsoft-foundry-toolkit-net-piovano-gquce) |
| 02 | One toolbox to rule them all | Governed tools: an inventory MCP server in C#, an orders API and product knowledge in one Foundry Toolbox | [02-toolboxes-and-mcp](02-toolboxes-and-mcp) | [Read](https://www.linkedin.com/pulse/one-toolbox-rule-them-all-foundry-toolboxes-mcp-net-pablo-piovano-o2lzc/) |
| 03 | Agents that work as a team | A team of agents: analyst, inventory planner and reviewer in one Agent Framework workflow | [03-multi-agent-workflows](03-multi-agent-workflows) | Coming soon |
| 04 | Ship it where people work | The agent published to Teams and Microsoft 365 Copilot, with human approval | Coming soon | Coming soon |

## How to follow the series

1. **Read the article** for the part. It tells the story: what I built, what broke and what I learned.
2. **Open the part's folder.** Its README shows what you will build, the code to read first, and how
   to deploy it.
3. **Deploy it and ask the sample questions.** Each README lists them, with the answers to expect.
4. **Clean up** with `azd down`, then go to the next part. The link is at the top and bottom of
   each README.

Each folder holds the whole app as it stands at that part: the previous part plus what is new. You
never need code from another folder, so you can also start at any part.

## Each part includes

- A README with the same sections every time: what you will build, the code to read first, what it
  looks like, how to deploy it, what to ask it and how to run it locally
- The complete C# source, ready to deploy with the Azure Developer CLI (`azd`)
- Screenshots of the agent running, and an architecture diagram from Part 2 on
- The package versions it is pinned to, and notes on the problems I hit
- A link to the article

## What you need

- .NET 10 SDK
- Azure Developer CLI 1.40.1 or later
- An Azure subscription where you can create a Microsoft Foundry resource (and Azure Container Apps,
  from Part 2 on)
- PowerShell 7, from Part 2 on
- Optional: VS Code with the Foundry Toolkit extension, for Agent Inspector

Each part's README lists the exact `azd` extensions it needs.

## Quick start

```powershell
git clone https://github.com/ppiova/foundry-agents-dotnet
cd foundry-agents-dotnet/01-prototype-to-production
azd ext install azure.ai.agents
azd auth login
azd provision
azd deploy
```

Then open the agent in the Foundry portal and ask: *Which region had the highest gross margin from
January to June?* The [Part 1 README](01-prototype-to-production) has the details.

## The scenario

Gulfwind Outfitters sells paddleboards, beach chairs, coolers, snorkel gear and sun care in four
stores: Sarasota, Tampa, St. Petersburg and Naples. The company and all of its data (sales,
inventory, orders and product guides) are synthetic.

## Cost and cleanup

Each folder deploys on its own, with its own `azure.yaml`. Run `azd down` in a part before you
deploy the next one, so you do not pay for two copies. From Part 2 on, the two tool services run as
small Container Apps, which cost a few dollars a month plus the container registry.

## Earlier snapshots

The articles for Parts 1 and 2 link to the git tags `part-1` and `part-2`. Those links still work:
each tag shows the repository as it was when its article came out, before the code moved into one
folder per part. The folders on `main` have the same code plus later fixes.

## Learn more

- [microsoft/agent-framework](https://github.com/microsoft/agent-framework): Microsoft Agent Framework
- [microsoft-foundry/foundry-samples](https://github.com/microsoft-foundry/foundry-samples): the
  official hosted-agent samples this code is adapted from
- [modelcontextprotocol/csharp-sdk](https://github.com/modelcontextprotocol/csharp-sdk): the MCP C#
  SDK used from Part 2 on

## Questions and feedback

Found a problem, or something that is not clear? [Open an issue](https://github.com/ppiova/foundry-agents-dotnet/issues).

## License

MIT. See [LICENSE](LICENSE).
