using System.Text.Json.Serialization;
using AbpAgent.HttpApi;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Volo.Abp;
using Volo.Abp.Domain.Entities;

namespace AbpAgent.Mcp;

/// <summary>Whether skills may use a tool.</summary>
public sealed record AgentMcpToolInput([property: JsonRequired] bool Allowed);

/// <summary>
/// The site's outside MCP servers (ADR 0003), for site admins: each with the tools it offers, asking it again, a tool
/// allowed for skills or taken back, and its calls.
/// </summary>
[Route(AgentRoutes.DefaultPrefix + "/mcp-servers")]
public class AgentSiteMcpServersController(AgentMcpTools tools) : AgentControllerBase
{
    [HttpGet]
    public async Task<List<AgentMcpServerDto>> List(CancellationToken ct)
    {
        await SiteAdminAsync(ct);
        return await tools.ServersAsync(null, ct);
    }

    /// <summary>Asks the server for its tools (as you, for one each person signs in to).</summary>
    [HttpPost("{serverId:guid}/discover")]
    public async Task<AgentMcpServerDto> Discover(Guid serverId, CancellationToken ct)
    {
        AgentActor actor = await SiteAdminAsync(ct);
        return await tools.DiscoverAsync(serverId, null, actor.Id, ct);
    }

    [HttpGet("{serverId:guid}/calls")]
    public async Task<List<AgentMcpToolCallDto>> Calls(Guid serverId, CancellationToken ct)
    {
        await SiteAdminAsync(ct);
        return await tools.CallsAsync(serverId, null, ct);
    }

    [HttpPut("tools/{toolId:guid}"), AgentSensitive]
    public async Task<AgentMcpToolDto> SetAllowed(Guid toolId, [FromBody] AgentMcpToolInput input, CancellationToken ct)
    {
        await SiteAdminAsync(ct);
        return await tools.SetAllowedAsync(toolId, input.Allowed, null, ct);
    }
}

/// <summary>A scope's own outside MCP servers, for its admins.</summary>
[Route(AgentRoutes.DefaultPrefix + "/scopes/{scope}/mcp-servers")]
public class AgentScopeMcpServersController(AgentMcpTools tools) : AgentControllerBase
{
    [HttpGet]
    public async Task<List<AgentMcpServerDto>> List(string scope, CancellationToken ct) => await tools.ServersAsync((await ManagedAsync(scope, ct)).Scope, ct);

    [HttpPost("{serverId:guid}/discover")]
    public async Task<AgentMcpServerDto> Discover(string scope, Guid serverId, CancellationToken ct)
    {
        (AgentActor actor, Guid id) = await ManagedAsync(scope, ct);
        return await tools.DiscoverAsync(serverId, id, actor.Id, ct);
    }

    [HttpGet("{serverId:guid}/calls")]
    public async Task<List<AgentMcpToolCallDto>> Calls(string scope, Guid serverId, CancellationToken ct) =>
        await tools.CallsAsync(serverId, (await ManagedAsync(scope, ct)).Scope, ct);

    [HttpPut("tools/{toolId:guid}"), AgentSensitive]
    public async Task<AgentMcpToolDto> SetAllowed(string scope, Guid toolId, [FromBody] AgentMcpToolInput input, CancellationToken ct) =>
        await tools.SetAllowedAsync(toolId, input.Allowed, (await ManagedAsync(scope, ct)).Scope, ct);

    private async Task<(AgentActor Actor, Guid Scope)> ManagedAsync(string scope, CancellationToken ct)
    {
        AgentActor actor = await CallerAsync(ct);
        AgentScopeRef found = await HttpContext.RequestServices.GetRequiredService<IAgentScopes>().FindAsync(actor, scope, ct)
            ?? throw new EntityNotFoundException($"There's no scope \"{scope}\".");
        return await HttpContext.RequestServices.GetRequiredService<IAgentRights>().ManagesScopeAsync(actor, found.Id, ct)
            ? (actor, found.Id)
            : throw new UserFriendlyException($"Only {found.Key}'s admins manage its MCP servers.", AgentErrorCodes.Forbidden);
    }
}

/// <summary>The outside servers an agent may use, for whoever manages it.</summary>
[Route(AgentRoutes.DefaultPrefix + "/agents/{id:guid}/mcp-servers")]
public class AgentMcpServersController(AgentMcpGrants grants) : AgentControllerBase
{
    [HttpGet]
    public async Task<List<AgentMcpServerChoice>> List(Guid id, CancellationToken ct) => await grants.ListAsync(await CallerAsync(ct), id, ct);

    [HttpPut, AgentSensitive]
    public async Task<List<AgentMcpServerChoice>> Set(Guid id, [FromBody] AgentMcpServersInput input, CancellationToken ct) =>
        await grants.SetAsync(await CallerAsync(ct), id, input.ServerIds, ct);
}
