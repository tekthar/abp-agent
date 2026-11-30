using System.Text.Json;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Volo.Abp.DependencyInjection;

namespace AbpAgent.Mcp;

/// <summary>
/// AbpAgent as an MCP client of an outside server (ADR 0003): one session per use, over Streamable HTTP, with the headers
/// the host gives, through the named HTTP client <see cref="HttpClientName"/> (where the host adds its outbound guard).
/// </summary>
public sealed class AgentMcpClient(IHttpClientFactory http, ILoggerFactory loggers) : ITransientDependency
{
    public const string HttpClientName = "AbpAgent.Mcp";

    /// <summary>Whether a tool only reads, as its server says: read-only and not destructive (MCP's behaviour hints).</summary>
    public static bool ReadsOnly(Tool tool) => tool.Annotations?.ReadOnlyHint == true && tool.Annotations?.DestructiveHint != true;

    public static bool Destructive(Tool tool) => tool.Annotations?.DestructiveHint == true;

    /// <summary>A tool's title: its own (2026-07-28), or its annotations' (2025-06-18).</summary>
    public static string? Title(Tool tool) => tool.Title ?? tool.Annotations?.Title;

    public async Task<IReadOnlyList<Tool>> ToolsAsync(string name, AgentMcpEndpoint endpoint, CancellationToken cancellationToken)
    {
        await using McpClient client = await ConnectAsync(name, endpoint, cancellationToken);
        return [.. (await client.ListToolsAsync(cancellationToken: cancellationToken)).Select(t => t.ProtocolTool)];
    }

    public async Task<CallToolResult> CallAsync(string name, AgentMcpEndpoint endpoint, string tool, JsonElement input, CancellationToken cancellationToken)
    {
        await using McpClient client = await ConnectAsync(name, endpoint, cancellationToken);
        Dictionary<string, object?> arguments = input.ValueKind == JsonValueKind.Object
            ? input.EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value.Clone())
            : [];
        return await client.CallToolAsync(tool, arguments, cancellationToken: cancellationToken);
    }

    private async Task<McpClient> ConnectAsync(string name, AgentMcpEndpoint endpoint, CancellationToken cancellationToken)
    {
        HttpClientTransport transport = new(new HttpClientTransportOptions
        {
            Endpoint = endpoint.Address, Name = name, TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string>(endpoint.Headers), ConnectionTimeout = TimeSpan.FromSeconds(30),
        }, http.CreateClient(HttpClientName), loggers, ownsHttpClient: true);
        try
        {
            return await McpClient.CreateAsync(transport, new McpClientOptions
            {
                ClientInfo = new Implementation { Name = "abp-agent", Version = typeof(AgentMcpClient).Assembly.GetName().Version?.ToString(3) ?? "0" },
            }, loggers, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or McpException or TimeoutException or IOException or TaskCanceledException
                                   && !cancellationToken.IsCancellationRequested)
        {
            await transport.DisposeAsync();
            throw new AgentMcpServerException($"{name} couldn't be reached: {ex.Message}");
        }
    }
}
