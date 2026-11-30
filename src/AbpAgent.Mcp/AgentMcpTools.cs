using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Entities;

namespace AbpAgent.Mcp;

/// <summary>An outside server's tool, as its admins see it.</summary>
public sealed record AgentMcpToolDto(Guid Id, string Name, string FullName, string? Title, string Description, bool ReadOnly, bool Destructive, bool Allowed,
    DateTime SeenAt);

/// <summary>An outside server with the tools it offers.</summary>
public sealed record AgentMcpServerDto(Guid ServerId, string Name, string Prefix, string Status, bool EachPerson, List<AgentMcpToolDto> Tools);

/// <summary>A call to an outside tool: when, for whom, from where, and how it went.</summary>
public sealed record AgentMcpToolCallDto(DateTime At, Guid AccountId, string? AccountName, Guid? ScopeId, string Tool, string Caller, string Outcome, string? Error,
    int DurationMs);

/// <summary>A tool skills may use now: its full name, what it does, its input, and its server.</summary>
public sealed record AgentMcpUsableTool(string FullName, string? Title, string Description, JsonElement InputSchema, Guid ServerId, string Name);

/// <summary>
/// A tool an agent may be given: whatever it does, with whether its server marks it read-only, whether the server's admin
/// allowed it, and whether each person signs in to the server.
/// </summary>
public sealed record AgentMcpAgentTool(string FullName, string? Title, string Description, JsonElement InputSchema, Guid ServerId, string Server, string Name,
    bool ReadOnly, bool Allowed, bool EachPerson);

/// <summary>
/// Outside MCP servers' tools (ADR 0003): found on a server, allowed for skills by an admin of the server's scope (only
/// the ones the server marks read-only), offered to agents given the server, and called with the server's key or the
/// person's own sign-in, each call kept with who asked. A site server's tools are offered everywhere; a scope's, only there.
/// </summary>
public sealed class AgentMcpTools(AgentMcpDb mcpDb, IAgentMcpServers servers, AgentMcpClient client, IAgentAudit audit, IAgentAccounts accounts,
    IAgentActingScope acting, ILogger<AgentMcpTools> logger) : ITransientDependency
{
    /// <summary>A tool allowed or taken back.</summary>
    public const string AuditType = "agent.mcp-tool";

    public const int MaxTools = 200;

    private static readonly JsonElement AnyObject = JsonDocument.Parse("""{"type":"object"}""").RootElement.Clone();

    /// <summary>A scope's servers (the site's when none), with the tools last found on them.</summary>
    public async Task<List<AgentMcpServerDto>> ServersAsync(Guid? scopeId, CancellationToken ct)
    {
        List<AgentMcpServer> own = [.. (await servers.ListAsync(ct)).Where(s => s.ScopeId == scopeId).OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)];
        List<Guid> ids = [.. own.Select(s => s.Id)];
        List<AgentMcpTool> tools = await mcpDb.RunAsync(db => db.McpTools.AsNoTracking().Where(t => ids.Contains(t.ServerId)).OrderBy(t => t.Name).ToListAsync(ct), ct);
        return [.. own.Select(s => new AgentMcpServerDto(s.Id, s.Name, s.Prefix, s.Status, s.EachPerson, [.. tools.Where(t => t.ServerId == s.Id).Select(Dto)]))];
    }

    /// <summary>
    /// Asks a server of the scope for its tools, as <paramref name="personId"/> for one each person signs in to: new ones are
    /// kept switched off, gone ones go, and one no longer read-only can't stay allowed. A prefix belongs to one server
    /// wherever its tools are offered.
    /// </summary>
    public async Task<AgentMcpServerDto> DiscoverAsync(Guid serverId, Guid? scopeId, Guid? personId, CancellationToken ct)
    {
        IReadOnlyList<AgentMcpServer> all = await servers.ListAsync(ct);
        AgentMcpServer server = Scoped(all, serverId, scopeId);
        if (!AgentMcpNames.IsServerPrefix(server.Prefix))
        {
            throw new UserFriendlyException($"{server.Name}'s prefix is lowercase letters, digits and underscores (at most 20), starting with a letter.");
        }

        // A scope's server may not take a site server's prefix, nor the site's a scope's: a run sees both.
        if (all.Any(s => s.Id != serverId && s.Prefix == server.Prefix && (scopeId is null || s.ScopeId is null || s.ScopeId == scopeId)))
        {
            throw new UserFriendlyException($"Another MCP server here already uses the prefix {server.Prefix}; give this one its own.");
        }

        IReadOnlyList<Tool> found;
        try
        {
            found = await client.ToolsAsync(server.Name, await servers.EndpointAsync(serverId, server.EachPerson ? personId : null, ct), ct);
        }
        catch (AgentMcpServerException ex)
        {
            throw new UserFriendlyException(ex.Message);
        }

        await mcpDb.RunAsync(async db =>
        {
            Dictionary<string, AgentMcpTool> known = await db.McpTools.Where(t => t.ServerId == serverId).ToDictionaryAsync(t => t.Name, ct);
            DateTime now = DateTime.UtcNow;
            List<Tool> kept = [.. found.Where(t => t.Name is { Length: > 0 and <= 128 }).Take(MaxTools)];
            foreach (Tool tool in kept)
            {
                if (!known.TryGetValue(tool.Name, out AgentMcpTool? row))
                {
                    row = new AgentMcpTool(Guid.NewGuid(), serverId, server.ScopeId, tool.Name);
                    await db.McpTools.AddAsync(row, ct);
                }

                row.FullName = AgentMcpNames.Full(server.Prefix, tool.Name);
                row.Title = AgentMcpClient.Title(tool) is { } title ? Cut(title, 200) : null;
                row.Description = Cut(tool.Description ?? "", 2000);
                string schema = tool.InputSchema.ValueKind == JsonValueKind.Object ? tool.InputSchema.GetRawText() : "";
                row.InputSchema = schema.Length is > 0 and <= 20_000 ? schema : """{"type":"object"}""";
                (row.ReadOnly, row.Destructive) = (AgentMcpClient.ReadsOnly(tool), AgentMcpClient.Destructive(tool));
                row.Allowed &= row.ReadOnly;
                row.SeenAt = now;
            }

            HashSet<string> present = [.. kept.Select(t => t.Name)];
            db.McpTools.RemoveRange(known.Values.Where(t => !present.Contains(t.Name)));
        }, ct, requiresNew: true);
        return (await ServersAsync(scopeId, ct)).First(s => s.ServerId == serverId);
    }

    /// <summary>Allows a tool for skills, or takes it back; only one its server marks read-only can be allowed. Audited.</summary>
    public async Task<AgentMcpToolDto> SetAllowedAsync(Guid toolId, bool allowed, Guid? scopeId, CancellationToken ct)
    {
        AgentMcpTool tool = await mcpDb.RunAsync(async db =>
        {
            AgentMcpTool found = await db.McpTools.FirstOrDefaultAsync(t => t.Id == toolId && t.ScopeId == scopeId, ct)
                ?? throw new EntityNotFoundException(typeof(AgentMcpTool), toolId);
            if (allowed && !found.ReadOnly)
            {
                throw new UserFriendlyException($"{found.Name} isn't marked read-only by its server, so skills can't use it.");
            }

            found.Allowed = allowed;
            return found;
        }, ct, requiresNew: true);
        await audit.WriteAsync(AuditType, "McpTool", tool.Id, tool.FullName, new { server = tool.ServerId, scope = scopeId, allowed }, ct);
        return Dto(tool);
    }

    /// <summary>
    /// The outside tools skills may use in a scope (none: the site's): allowed, read-only, on a site server or the scope's
    /// own, whose server is still there.
    /// </summary>
    public async Task<List<AgentMcpUsableTool>> UsableAsync(Guid? scopeId, CancellationToken ct)
    {
        HashSet<Guid> live = [.. (await servers.ListAsync(ct)).Where(s => s.ScopeId is null || s.ScopeId == scopeId).Select(s => s.Id)];
        List<AgentMcpTool> tools = await mcpDb.RunAsync(db => db.McpTools.AsNoTracking()
            .Where(t => t.Allowed && t.ReadOnly && (t.ScopeId == null || t.ScopeId == scopeId)).OrderBy(t => t.ScopeId == null).ToListAsync(ct), ct);
        return [.. tools.Where(t => live.Contains(t.ServerId)).GroupBy(t => t.FullName).Select(g => g.First())
            .Select(t => new AgentMcpUsableTool(t.FullName, t.Title, t.Description, Schema(t.InputSchema), t.ServerId, t.Name))];
    }

    /// <summary>
    /// The tools of these servers an agent may be given in a scope: every tool each offers, on a site server or the scope's
    /// own, with whether its admin allowed it and whether each person signs in.
    /// </summary>
    public async Task<List<AgentMcpAgentTool>> ForAgentAsync(IReadOnlyCollection<Guid> serverIds, Guid? scopeId, CancellationToken ct)
    {
        if (serverIds.Count == 0)
        {
            return [];
        }

        Dictionary<Guid, AgentMcpServer> reachable = (await servers.ListAsync(ct))
            .Where(s => serverIds.Contains(s.Id) && (s.ScopeId is null || s.ScopeId == scopeId)).ToDictionary(s => s.Id);
        List<Guid> ids = [.. reachable.Keys];
        List<AgentMcpTool> tools = await mcpDb.RunAsync(db => db.McpTools.AsNoTracking().Where(t => ids.Contains(t.ServerId)).OrderBy(t => t.FullName).ToListAsync(ct), ct);
        return [.. tools.GroupBy(t => t.FullName).Select(g => g.First()).Select(t => new AgentMcpAgentTool(t.FullName, t.Title, t.Description, Schema(t.InputSchema),
            t.ServerId, reachable[t.ServerId].Name, t.Name, t.ReadOnly, t.Allowed, reachable[t.ServerId].EachPerson))];
    }

    /// <summary>
    /// Calls a server's tool for a person in a scope, with the server's key or the person's own sign-in, and keeps the call
    /// with what asked. The answer is its structured content or its text; the server's own error comes back as an error.
    /// </summary>
    public async Task<AgentToolResult> CallAsync(Guid serverId, string name, string fullName, JsonElement input, Guid personId, Guid? scopeId, string caller,
        CancellationToken ct)
    {
        Stopwatch clock = Stopwatch.StartNew();
        AgentMcpToolCall call = new(Guid.NewGuid())
        {
            At = DateTime.UtcNow, AccountId = personId, ScopeId = scopeId, ServerId = serverId, Tool = Cut(fullName, 64), Caller = Cut(caller, 200),
        };
        try
        {
            AgentMcpServer server = (await servers.ListAsync(ct)).FirstOrDefault(s => s.Id == serverId)
                ?? throw new AgentMcpServerException($"{fullName}'s server is gone.");
            if (server.ScopeId is { } owner && owner != scopeId)
            {
                throw new AgentMcpServerException($"{fullName} belongs to another scope.");
            }

            CallToolResult result = await client.CallAsync(server.Name, await servers.EndpointAsync(serverId, server.EachPerson ? personId : null, ct), name, input, ct);
            string content = result.StructuredContent is { } structured ? structured.GetRawText()
                : string.Join("\n", result.Content.OfType<TextContentBlock>().Select(t => t.Text));
            (call.Outcome, call.Error) = result.IsError == true ? ("error", Cut(content, 1000)) : ("ok", null);
            return new AgentToolResult(content.Length > 50_000 ? content[..50_000] : content, result.IsError == true);
        }
        catch (Exception ex) when (ex is AgentMcpServerException or McpException or HttpRequestException or TimeoutException)
        {
            (call.Outcome, call.Error) = ("failed", Cut(ex.Message, 1000));
            return new AgentToolResult($"{fullName} failed: {ex.Message}", true);
        }
        finally
        {
            call.DurationMs = (int)clock.ElapsedMilliseconds;
            try
            {
                // The call's log is the package's, not the act's: kept even in an act that may only read.
                using IDisposable? keeping = acting.Keeping();
                await mcpDb.RunAsync(async db => await db.McpToolCalls.AddAsync(call, CancellationToken.None), CancellationToken.None, requiresNew: true);
            }
            catch (Exception ex) when (ex is DbUpdateException or InvalidOperationException)
            {
                logger.LogWarning(ex, "A call to {Tool} couldn't be kept", fullName);
            }
        }
    }

    /// <summary>A server's latest calls (100), newest first, with who each was for.</summary>
    public async Task<List<AgentMcpToolCallDto>> CallsAsync(Guid serverId, Guid? scopeId, CancellationToken ct)
    {
        Scoped(await servers.ListAsync(ct), serverId, scopeId);
        List<AgentMcpToolCall> calls = await mcpDb.RunAsync(db => db.McpToolCalls.AsNoTracking().Where(c => c.ServerId == serverId).OrderByDescending(c => c.At)
            .Take(100).ToListAsync(ct), ct);
        IReadOnlyDictionary<Guid, AgentPerson> people = await accounts.GetManyAsync([.. calls.Select(c => c.AccountId).Distinct()], ct);
        return [.. calls.Select(c => new AgentMcpToolCallDto(c.At, c.AccountId, people.GetValueOrDefault(c.AccountId)?.DisplayName, c.ScopeId, c.Tool, c.Caller,
            c.Outcome, c.Error, c.DurationMs))];
    }

    /// <summary>A person's calls, oldest first, for an export of their data.</summary>
    public Task<List<AgentMcpToolCall>> CallsOfAsync(Guid accountId, CancellationToken ct) =>
        mcpDb.RunAsync(db => db.McpToolCalls.AsNoTracking().Where(c => c.AccountId == accountId).OrderBy(c => c.At).ToListAsync(ct), ct);

    /// <summary>Deletes calls older than <paramref name="before"/>, at most <paramref name="batch"/>, sparing the people <paramref name="held"/>; how many went.</summary>
    public Task<int> DeleteCallsBeforeAsync(DateTime before, IReadOnlyCollection<Guid> held, int batch, CancellationToken ct)
    {
        Guid[] spared = [.. held];
        return mcpDb.RunAsync(db => db.McpToolCalls.Where(c => c.At < before && !spared.Contains(c.AccountId)).OrderBy(c => c.At).Take(batch).ExecuteDeleteAsync(ct), ct,
            requiresNew: true);
    }

    /// <summary>What holds a server, for a host about to delete its connection: tools allowed for skills, agents given it.</summary>
    public async Task<IReadOnlyList<string>> UsesAsync(Guid serverId, CancellationToken ct)
    {
        (int allowed, int agents) = await mcpDb.RunAsync(async db => (await db.McpTools.CountAsync(t => t.ServerId == serverId && t.Allowed, ct),
            await db.McpServerGrants.CountAsync(g => g.ServerId == serverId, ct)), ct);
        List<string> uses = [];
        if (allowed > 0)
        {
            uses.Add(allowed == 1 ? "a tool allowed for skills" : $"{allowed} tools allowed for skills");
        }

        if (agents > 0)
        {
            uses.Add(agents == 1 ? "an agent" : $"{agents} agents");
        }

        return uses;
    }

    /// <summary>A server gone (its connection deleted): its tools and the agents' grants of it go; its calls stay with the log.</summary>
    public Task ForgetServerAsync(Guid serverId, CancellationToken ct) => mcpDb.RunAsync(async db =>
    {
        await db.McpTools.Where(t => t.ServerId == serverId).ExecuteDeleteAsync(ct);
        await db.McpServerGrants.Where(g => g.ServerId == serverId).ExecuteDeleteAsync(ct);
    }, ct, requiresNew: true);

    /// <summary>A scope deleted for good: its servers' tools, its calls, and its agents' grants go.</summary>
    public Task ForgetScopeAsync(Guid scopeId, IReadOnlyCollection<Guid> ownAgents, CancellationToken ct)
    {
        Guid[] agents = [.. ownAgents];
        return mcpDb.RunAsync(async db =>
        {
            await db.McpTools.Where(t => t.ScopeId == scopeId).ExecuteDeleteAsync(ct);
            await db.McpToolCalls.Where(c => c.ScopeId == scopeId).ExecuteDeleteAsync(ct);
            await db.McpServerGrants.Where(g => agents.Contains(g.AgentId)).ExecuteDeleteAsync(ct);
        }, ct, requiresNew: true);
    }

    private static AgentMcpServer Scoped(IReadOnlyList<AgentMcpServer> all, Guid serverId, Guid? scopeId) =>
        all.FirstOrDefault(s => s.Id == serverId && s.ScopeId == scopeId) ?? throw new EntityNotFoundException("There's no such MCP server here.");

    private static JsonElement Schema(string json)
    {
        try
        {
            return JsonDocument.Parse(json).RootElement is { ValueKind: JsonValueKind.Object } schema ? schema.Clone() : AnyObject;
        }
        catch (JsonException)
        {
            return AnyObject;
        }
    }

    private static AgentMcpToolDto Dto(AgentMcpTool t) => new(t.Id, t.Name, t.FullName, t.Title, t.Description, t.ReadOnly, t.Destructive, t.Allowed, t.SeenAt);

    private static string Cut(string text, int max) => text.Length > max ? text[..max] : text;
}
