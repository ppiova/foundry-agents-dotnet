// The Part 2 toolbox, opened with our own MCP client so each team member gets only the tools it needs.
// Connection pattern adapted from the foundry-toolbox-mcp-skills sample in microsoft-foundry/foundry-samples (MIT).

using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using Azure.Core;
using Microsoft.Extensions.AI;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

// What the policy checks and the order desk need from the toolbox: call one tool and get its text.
// An interface, so the tests can run the real desks against a stub with the same data.
interface IToolboxClient
{
    Task<string> CallAsync(string name, Dictionary<string, object?> arguments, CancellationToken cancellationToken);
}

// The tool list is read once at startup. Tool calls go through the toolbox endpoint on every request.
sealed partial class Toolbox(McpClient client, IReadOnlyDictionary<string, McpClientTool> tools) : IToolboxClient, IAsyncDisposable
{
    public static async Task<Toolbox> ConnectAsync(Uri projectEndpoint, string name, TokenCredential credential)
    {
        var endpoint = new Uri($"{projectEndpoint.ToString().TrimEnd('/')}/toolboxes/{name}/mcp?api-version=v1");
        var http = new HttpClient(new FoundryTokenHandler(credential));
        var client = await McpClient.CreateAsync(new HttpClientTransport(
            new HttpClientTransportOptions { Endpoint = endpoint, Name = name, TransportMode = HttpTransportMode.StreamableHttp }, http));
        var tools = await client.ListToolsAsync();
        Console.WriteLine($"Toolbox '{name}': {tools.Count} tools ({string.Join(", ", tools.Select(t => t.Name))}).");
        return new Toolbox(client, tools.ToDictionary(t => t.Name));
    }

    // Least privilege: a team member sees only the tools named here.
    public AITool[] Select(params string[] names) =>
        [.. names.Select(n => new TextResultTool(tools.TryGetValue(n, out var tool) ? tool
            : throw new InvalidOperationException($"Tool '{n}' is not in the toolbox. Available: {string.Join(", ", tools.Keys)}.")))];

    // For code that calls a tool directly (the policy checks and the order desk). No model involved.
    public async Task<string> CallAsync(string name, Dictionary<string, object?> arguments, CancellationToken cancellationToken)
    {
        CallToolResult result;
        try
        {
            result = await client.CallToolAsync(name, arguments, cancellationToken: cancellationToken);
        }
        catch (McpProtocolException ex)
        {
            throw new InvalidOperationException($"{name} failed: {ErrorMessage(ex.Message)}", ex);
        }
        var text = TextResultTool.TextOf(result);
        return result.IsError == true ? throw new InvalidOperationException($"{name} failed: {text}") : text;
    }

    // When an OpenAPI tool gets an HTTP error (a 409 from the orders API, for example), the toolbox answers with a
    // protocol error whose message also holds the upstream request: URL, headers and body. Keep only the API's own
    // message, so nothing about the tool's address reaches the chat.
    public static string ErrorMessage(string toolboxError) =>
        UpstreamBody().Match(toolboxError) is { Success: true } m ? m.Groups["message"].Value.Trim() : "The tool call failed.";

    [GeneratedRegex(@"upstream response body: \\*""(?<message>[^""\\]+)")]
    private static partial Regex UpstreamBody();

    public ValueTask DisposeAsync() => client.DisposeAsync();

    // Returns only the text of a tool result. OpenAPI results also carry the tool configuration in _meta,
    // spec included; the model does not need it, and it costs tokens on every call.
    internal sealed class TextResultTool(McpClientTool tool) : DelegatingAIFunction(tool)
    {
        protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
        {
            try
            {
                return TextOf(await tool.CallAsync(arguments, cancellationToken: cancellationToken));
            }
            catch (McpProtocolException ex)
            {
                return $"Error: {ErrorMessage(ex.Message)}";
            }
        }

        // Text blocks from MCP and OpenAPI tools, and the text of embedded resources: file search returns each
        // matching guide snippet as a resource.
        public static string TextOf(CallToolResult result) =>
            string.Join("\n", result.Content.Select(block => block switch
            {
                TextContentBlock text => text.Text,
                EmbeddedResourceBlock { Resource: TextResourceContents resource } => resource.Text,
                _ => null,
            }).OfType<string>());
    }

    // Every toolbox call carries a Foundry token: your azd sign-in locally, the agent identity when hosted.
    sealed class FoundryTokenHandler(TokenCredential credential) : HttpClientHandler
    {
        static readonly TokenRequestContext Scope = new(["https://ai.azure.com/.default"]);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var token = await credential.GetTokenAsync(Scope, cancellationToken);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
            request.Headers.TryAddWithoutValidation("Foundry-Features", "Toolboxes=V1Preview");
            return await base.SendAsync(request, cancellationToken);
        }
    }
}
