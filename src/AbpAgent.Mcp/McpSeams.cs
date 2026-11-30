using System.Text.RegularExpressions;

namespace AbpAgent.Mcp;

/// <summary>
/// An outside MCP server, as the host keeps it (a connection): where it belongs (none for the site's), its name, the
/// prefix its tools take (<c>mcp__{prefix}__{tool}</c>), its status, and whether each person signs in to it with their own
/// account (else everyone shares the one the host keeps).
/// </summary>
public sealed record AgentMcpServer(Guid Id, Guid? ScopeId, string Name, string Prefix, string Status, bool EachPerson);

/// <summary>Where to reach a server: its Streamable HTTP address, and the headers to send (its key, or a person's sign-in).</summary>
public sealed record AgentMcpEndpoint(Uri Address, IReadOnlyDictionary<string, string> Headers);

/// <summary>A server that can't be reached as asked (no sign-in yet, a bad address); the message says why, in words.</summary>
public sealed class AgentMcpServerException(string message) : Exception(message);

/// <summary>
/// The host's MCP servers (ADR 0003): its connections of that kind. AbpAgent.Mcp never keeps a credential; it asks for
/// an endpoint each time it calls.
/// </summary>
public interface IAgentMcpServers
{
    /// <summary>Every MCP server the host has: the site's and every scope's.</summary>
    Task<IReadOnlyList<AgentMcpServer>> ListAsync(CancellationToken cancellationToken);

    /// <summary>
    /// The server's address and headers: its shared key, or, for a server each person signs in to, <paramref name="personId"/>'s
    /// own sign-in. <see cref="AgentMcpServerException"/> when it can't (that person hasn't signed in to it).
    /// </summary>
    Task<AgentMcpEndpoint> EndpointAsync(Guid serverId, Guid? personId, CancellationToken cancellationToken);
}

/// <summary>Names: a server's prefix, and a tool's full name.</summary>
public static partial class AgentMcpNames
{
    public const string Prefix = "mcp__";

    /// <summary>Whether a tool's name is an outside server's.</summary>
    public static bool IsOutside(string name) => name.StartsWith(Prefix, StringComparison.Ordinal);

    /// <summary>A server's prefix: lowercase letters, digits and underscores, at most 20, starting with a letter.</summary>
    public static bool IsServerPrefix(string? prefix) => prefix is not null && ServerPrefix().IsMatch(prefix);

    /// <summary>What a model calls a server's tool: <c>mcp__{prefix}__{name}</c>, made to fit a tool's name (at most 64).</summary>
    public static string Full(string prefix, string name)
    {
        string full = $"{Prefix}{prefix}__{NotName().Replace(name, "_")}";
        return full.Length > 64 ? full[..64] : full;
    }

    [GeneratedRegex(@"^[a-z][a-z0-9_]{0,19}$", RegexOptions.None, 1000)]
    private static partial Regex ServerPrefix();

    [GeneratedRegex(@"[^A-Za-z0-9_-]", RegexOptions.None, 1000)]
    private static partial Regex NotName();
}
