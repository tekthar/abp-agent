using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Volo.Abp;
using Volo.Abp.DependencyInjection;

namespace AbpAgent.Mcp;

/// <summary>A server an agent could be given, as its managers see it: whether it has it, and whether this person may give it.</summary>
public sealed record AgentMcpServerChoice(Guid ServerId, string Name, string? ScopeKey, bool EachPerson, string Status, bool Given, bool MayGive);

/// <summary>Which servers an agent may use: the whole list, replacing what it had.</summary>
public sealed record AgentMcpServersInput(List<Guid> ServerIds);

/// <summary>
/// The servers an agent may use (ADR 0003): a site agent the site's; a scope's own agent the site's and its scope's. One
/// each person signs in to may be given by anyone who manages the agent, as a run acts with its starter's own account. A
/// shared one acts with one account for everyone, so only who manages that server may give it: a site admin for the
/// site's, the scope's admins for its own. Anyone who manages the agent may take one away.
/// </summary>
public sealed class AgentMcpGrants(AgentMcpDb mcpDb, AgentService agents, IAgentMcpServers servers, IAgentScopes scopes, IAgentRights rights, IAgentAudit audit)
    : ITransientDependency
{
    public const string AuditType = "agent.mcp-servers";

    public async Task<List<AgentMcpServerChoice>> ListAsync(AgentActor actor, Guid agentId, CancellationToken ct)
    {
        (AgentInfo agent, AgentScopeRef? scope) = await AgentAsync(actor, agentId, ct);
        IReadOnlyList<AgentMcpServer> available = await AvailableAsync(scope, ct);
        HashSet<Guid> given = await GivenAsync(agentId, ct);
        List<AgentMcpServerChoice> choices = [];
        foreach (AgentMcpServer server in available)
        {
            choices.Add(new AgentMcpServerChoice(server.Id, server.Name, server.ScopeId is null ? null : scope?.Key, server.EachPerson, server.Status,
                given.Contains(server.Id), await MayGiveAsync(actor, server, ct)));
        }

        _ = agent;
        return choices;
    }

    public async Task<List<AgentMcpServerChoice>> SetAsync(AgentActor actor, Guid agentId, IReadOnlyCollection<Guid> wanted, CancellationToken ct)
    {
        (AgentInfo agent, AgentScopeRef? scope) = await AgentAsync(actor, agentId, ct);
        Dictionary<Guid, AgentMcpServer> available = (await AvailableAsync(scope, ct)).ToDictionary(s => s.Id);
        HashSet<Guid> given = await GivenAsync(agentId, ct);
        List<Guid> added = [.. wanted.Distinct().Where(id => !given.Contains(id))];
        List<Guid> removed = [.. given.Where(id => !wanted.Contains(id))];
        foreach (Guid id in added)
        {
            AgentMcpServer server = available.GetValueOrDefault(id)
                ?? throw new UserFriendlyException(agent.ScopeKey is null
                    ? "A site agent may use only the site's MCP servers."
                    : $"That isn't an MCP server {agent.ScopeKey}'s agents may use: the site's, or {agent.ScopeKey}'s own.");
            if (!await MayGiveAsync(actor, server, ct))
            {
                throw new UserFriendlyException($"{server.Name} acts with one account for everyone, so only who manages it may give it to an agent.",
                    AgentErrorCodes.Forbidden);
            }
        }

        await mcpDb.RunAsync(async db =>
        {
            await db.McpServerGrants.Where(g => g.AgentId == agentId && removed.Contains(g.ServerId)).ExecuteDeleteAsync(ct);
            await db.McpServerGrants.AddRangeAsync(added.Select(id => new AgentMcpServerGrant(agentId, id, actor.Id)), ct);
        }, ct, requiresNew: true);
        if (added.Count > 0 || removed.Count > 0)
        {
            await audit.WriteAsync(AuditType, "Agent", agentId, agent.Key,
                new { added = added.Select(id => available[id].Name), removed = removed.Select(id => available.GetValueOrDefault(id)?.Name ?? id.ToString()) }, ct);
        }

        return await ListAsync(actor, agentId, ct);
    }

    /// <summary>The servers the agent was given.</summary>
    public async Task<HashSet<Guid>> GivenAsync(Guid agentId, CancellationToken ct) =>
        [.. await mcpDb.RunAsync(db => db.McpServerGrants.AsNoTracking().Where(g => g.AgentId == agentId).Select(g => g.ServerId).ToListAsync(ct), ct)];

    /// <summary>An agent gone: its grants go.</summary>
    public Task ForgetAgentAsync(Guid agentId, CancellationToken ct) =>
        mcpDb.RunAsync(db => db.McpServerGrants.Where(g => g.AgentId == agentId).ExecuteDeleteAsync(ct), ct, requiresNew: true);

    private async Task<bool> MayGiveAsync(AgentActor actor, AgentMcpServer server, CancellationToken ct) =>
        server.EachPerson || (server.ScopeId is { } scope ? await rights.ManagesScopeAsync(actor, scope, ct) : await rights.IsSiteAdminAsync(actor, ct));

    /// <summary>The agent, for whoever manages it, and its scope (none for a site agent).</summary>
    private async Task<(AgentInfo Agent, AgentScopeRef? Scope)> AgentAsync(AgentActor actor, Guid agentId, CancellationToken ct)
    {
        AgentInfo agent = await agents.GetAsync(actor, agentId, ct);
        AgentScopeRef? scope = agent.ScopeKey is { Length: > 0 } key ? (await scopes.FindManyAsync([key], ct)).GetValueOrDefault(key) : null;
        return (agent, scope);
    }

    /// <summary>The servers an agent may be given: the site's, and for a scope's own agent, its scope's too.</summary>
    private async Task<IReadOnlyList<AgentMcpServer>> AvailableAsync(AgentScopeRef? scope, CancellationToken ct) =>
        [.. (await servers.ListAsync(ct)).Where(s => s.ScopeId is null || scope is not null && s.ScopeId == scope.Id)
            .OrderBy(s => s.ScopeId is not null).ThenBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)];
}

/// <summary>
/// A host's tools with outside servers' added (ADR 0003): register it as the host's IAgentTools, over the host's own (and
/// over a sandbox's wrapper, if there is one). Every member of the interface is forwarded, the default ones included.
/// </summary>
public sealed class AgentToolsWithMcp(IAgentTools host, AgentMcpTools mcp, AgentMcpGrants grants) : IAgentTools
{
    public Task<IReadOnlyList<AgentTool>> ListAsync(CancellationToken cancellationToken) => host.ListAsync(cancellationToken);

    /// <summary>
    /// The host's tools for the run, and the tools of the servers its agent was given, as ADR 0003's table sets out. A
    /// server each person signs in to is used with the sign-in of the person who started the run, so a run nobody started
    /// gets none of its tools.
    /// </summary>
    public async Task<IReadOnlyList<AgentTool>> ListAsync(AgentToolsFor run, CancellationToken cancellationToken)
    {
        IReadOnlyList<AgentTool> own = await host.ListAsync(run, cancellationToken);
        HashSet<string> taken = [.. own.Select(t => t.Name)];
        Guid? scope = run.ScopeId == Guid.Empty ? null : run.ScopeId;
        List<AgentMcpAgentTool> outside = await mcp.ForAgentAsync(await grants.GivenAsync(run.AgentId, cancellationToken), scope, cancellationToken);
        return [.. own, .. outside.Where(t => (run.StartedBy is not null || !t.EachPerson) && !taken.Contains(t.FullName)).Select(ForAgent)];
    }

    public async Task<AgentToolResult> RunAsync(string name, JsonElement input, AgentActing acting, CancellationToken cancellationToken)
    {
        if (!AgentMcpNames.IsOutside(name) || acting.AgentId is not { } agentId)
        {
            return await host.RunAsync(name, input, acting, cancellationToken);
        }

        // Checked again at the call: the agent still has the server, and it's the site's or the run's scope's.
        AgentMcpAgentTool? tool = (await mcp.ForAgentAsync(await grants.GivenAsync(agentId, cancellationToken), acting.ScopeId, cancellationToken))
            .FirstOrDefault(t => t.FullName == name);
        if (tool is null)
        {
            return await host.RunAsync(name, input, acting, cancellationToken);
        }

        if (tool.EachPerson && acting.StartedBy is null)
        {
            return new AgentToolResult($"{tool.Server} is used with each person's own sign-in, and nobody started this run.", true);
        }

        return await mcp.CallAsync(tool.ServerId, tool.Name, tool.FullName, input, tool.EachPerson ? acting.StartedBy!.Value : acting.ActorId, acting.ScopeId,
            $"agent:{agentId}", cancellationToken);
    }

    /// <summary>The host's tools for skills, and the outside tools allowed for skills in the scope.</summary>
    public async Task<IReadOnlyList<AgentTool>> ListForSkillsAsync(Guid? scopeId, CancellationToken cancellationToken)
    {
        IReadOnlyList<AgentTool> own = await host.ListForSkillsAsync(scopeId, cancellationToken);
        HashSet<string> taken = [.. own.Select(t => t.Name)];
        return [.. own, .. (await mcp.UsableAsync(scopeId, cancellationToken)).Where(t => !taken.Contains(t.FullName))
            .Select(t => new AgentTool(t.FullName, t.Title ?? t.Name, t.Description, t.InputSchema, ReadsOnly: true, FromPlugin: false, AgentToolReach.Outside))];
    }

    public async Task<AgentToolResult> RunForPersonAsync(string name, JsonElement input, AgentToolCaller caller, CancellationToken cancellationToken)
    {
        if (AgentMcpNames.IsOutside(name) && (await mcp.UsableAsync(caller.ScopeId, cancellationToken)).FirstOrDefault(t => t.FullName == name) is { } tool)
        {
            return await mcp.CallAsync(tool.ServerId, tool.Name, tool.FullName, input, caller.PersonId, caller.ScopeId, caller.Via, cancellationToken);
        }

        return await host.RunForPersonAsync(name, input, caller, cancellationToken);
    }

    /// <summary>An agent's tool for an outside server's (ADR 0003's table).</summary>
    internal static AgentTool ForAgent(AgentMcpAgentTool tool)
    {
        bool trustedRead = tool.ReadOnly && tool.Allowed;
        string about = tool.EachPerson ? "with the sign-in of the person who started the run" : "with one account for everyone";
        bool reads = trustedRead && tool.EachPerson;
        return new AgentTool(tool.FullName, tool.Title ?? tool.Name, $"{tool.Description} (On {tool.Server}, an outside server, {about}.)", tool.InputSchema,
            // A read the server marks and its admin allowed, with the person's own account, is the person reading: it runs.
            ReadsOnly: reads,
            // Anything else counts as a change elsewhere: it asks, never "Always", and undo can't take it back.
            FromPlugin: !reads,
            // With the person's own account it reads within what they may; one account for everyone may reach beyond it.
            tool.EachPerson ? AgentToolReach.Outside : AgentToolReach.Items)
        {
            AlwaysAsks = !trustedRead,
            OptIn = !trustedRead,
        };
    }
}
