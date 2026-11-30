using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Volo.Abp;
using Volo.Abp.Domain.Entities;

namespace AbpAgent.HttpApi;

/// <summary>Runs a skill once, as the caller, with this input; at a version (a branch, tag or commit) when one is given.</summary>
public sealed record AgentSkillTryInput(JsonNode? Input, string? Version, Guid? ItemId);

/// <summary>Runs a skill's examples as tests, at a version (a branch, so a pull request is tested before it's merged).</summary>
public sealed record AgentSkillTestInput(string? Version);

/// <summary>Whether a scope may have its own skills repository.</summary>
public sealed record AgentSkillScopeInput(bool OwnSkills);

/// <summary>
/// Skills (ADR 0002, docs/skills.md), the site's: its repository, every skill it sees, a skill's page, history, tries,
/// tests and runs, and which scopes may have their own repository. Site admins only. Skills change only in git.
/// </summary>
[Route(AgentRoutes.DefaultPrefix + "/skills")]
public class AgentSiteSkillsController(AgentSkills skills, AgentSkillSources sources) : AgentControllerBase
{
    [HttpGet]
    public async Task<AgentSkillScopeDto> Get(CancellationToken ct)
    {
        await SiteAdminAsync(ct);
        return await skills.ScopeAsync(null, ct);
    }

    [HttpPut("source"), AgentSensitive]
    public async Task<AgentSkillScopeDto> SetSource([FromBody] AgentSkillSourceInput input, CancellationToken ct)
    {
        await SiteAdminAsync(ct);
        await sources.SetAsync(null, input, ct);
        return await skills.ScopeAsync(null, ct);
    }

    [HttpDelete("source"), AgentSensitive]
    public async Task<AgentSkillScopeDto> RemoveSource(CancellationToken ct)
    {
        await SiteAdminAsync(ct);
        await sources.RemoveAsync(null, ct);
        return await skills.ScopeAsync(null, ct);
    }

    [HttpPost("source/sync")]
    public async Task<AgentSkillScopeDto> Sync(CancellationToken ct)
    {
        await SiteAdminAsync(ct);
        await sources.SyncScopeAsync(null, ct);
        return await skills.ScopeAsync(null, ct);
    }

    /// <summary>The scopes the site lets have their own skills repository.</summary>
    [HttpGet("scopes")]
    public async Task<List<AgentSkillScopeAllowedDto>> Scopes(CancellationToken ct)
    {
        await SiteAdminAsync(ct);
        return await skills.AllowedScopesAsync(ct);
    }

    /// <summary>Lets a scope have its own skills repository, or stops it; its repository stays, unused, until it's let again.</summary>
    [HttpPut("scopes/{scope}"), AgentSensitive]
    public async Task<AgentSkillScopeAllowedDto> SetScope(string scope, [FromBody] AgentSkillScopeInput input, CancellationToken ct)
    {
        AgentActor actor = await SiteAdminAsync(ct);
        AgentScopeRef found = (await HttpContext.RequestServices.GetRequiredService<IAgentScopes>().FindManyAsync([scope], ct)).GetValueOrDefault(scope)
            ?? throw new EntityNotFoundException($"There's no scope \"{scope}\".");
        return await skills.SetOwnSkillsAsync(found.Id, input.OwnSkills, actor.Id, ct);
    }

    /// <summary>A skill as the site sees it: the one in effect, or the one from <c>origin</c> (<c>site</c>, or the host's own).</summary>
    [HttpGet("{key}")]
    public async Task<AgentSkillViewDto> View(string key, [FromQuery] string? origin, CancellationToken ct)
    {
        await SiteAdminAsync(ct);
        return await skills.ViewAsync(null, key, origin, ct) ?? throw new EntityNotFoundException($"There's no skill \"{key}\".");
    }

    /// <summary>The commits that changed the skill's folder, newest first.</summary>
    [HttpGet("{key}/history")]
    public async Task<List<AgentSkillCommitDto>> History(string key, CancellationToken ct)
    {
        await SiteAdminAsync(ct);
        return await sources.HistoryAsync(null, key, ct);
    }

    /// <summary>Runs the skill once as you, on the site's models, with this input: nothing is changed, and it's counted.</summary>
    [HttpPost("{key}/try")]
    public async Task<AgentSkillRunResult> Try(string key, [FromBody] AgentSkillTryInput input, CancellationToken ct)
    {
        AgentActor actor = await SiteAdminAsync(ct);
        return await SkillHttp.RefusedAsHttp(() => skills.RunAsync(new AgentSkillRunRequest(actor.Id, null, key, input.Input, input.ItemId, "try", input.Version), ct));
    }

    [HttpPost("{key}/test")]
    public async Task<AgentSkillTestReportDto> Test(string key, [FromBody] AgentSkillTestInput input, CancellationToken ct)
    {
        AgentActor actor = await SiteAdminAsync(ct);
        return await SkillHttp.RefusedAsHttp(() => skills.TestAsync(actor.Id, null, key, input.Version, ct));
    }

    /// <summary>The skill's latest runs at the site (not those in scopes), without their input or output.</summary>
    [HttpGet("{key}/runs")]
    public async Task<List<AgentSkillRunDto>> Runs(string key, CancellationToken ct)
    {
        await SiteAdminAsync(ct);
        return await skills.RunsAsync(null, key, ct);
    }
}

/// <summary>
/// A scope's skills (ADR 0002), for the scope's admins: the skills in effect there (its own repository's, the site's,
/// the host's), read-only, and its own repository when the site allows it.
/// </summary>
[Route(AgentRoutes.DefaultPrefix + "/scopes/{scope}/skills")]
public class AgentScopeSkillsController(AgentSkills skills, AgentSkillSources sources) : AgentControllerBase
{
    [HttpGet]
    public async Task<AgentSkillScopeDto> Get(string scope, CancellationToken ct) => await skills.ScopeAsync((await ManagedAsync(scope, ct)).Scope, ct);

    [HttpPut("source"), AgentSensitive]
    public async Task<AgentSkillScopeDto> SetSource(string scope, [FromBody] AgentSkillSourceInput input, CancellationToken ct)
    {
        Guid id = (await ManagedAsync(scope, ct)).Scope;
        if (!await skills.OwnSkillsAsync(id, ct))
        {
            throw new UserFriendlyException($"The site doesn't let {scope} have a skills repository of its own. A site admin can allow it.", AgentErrorCodes.Forbidden);
        }

        await sources.SetAsync(id, input, ct);
        return await skills.ScopeAsync(id, ct);
    }

    [HttpDelete("source"), AgentSensitive]
    public async Task<AgentSkillScopeDto> RemoveSource(string scope, CancellationToken ct)
    {
        Guid id = (await ManagedAsync(scope, ct)).Scope;
        await sources.RemoveAsync(id, ct);
        return await skills.ScopeAsync(id, ct);
    }

    [HttpPost("source/sync")]
    public async Task<AgentSkillScopeDto> Sync(string scope, CancellationToken ct)
    {
        Guid id = (await ManagedAsync(scope, ct)).Scope;
        await sources.SyncScopeAsync(id, ct);
        return await skills.ScopeAsync(id, ct);
    }

    [HttpGet("{skill}")]
    public async Task<AgentSkillViewDto> View(string scope, string skill, [FromQuery] string? origin, CancellationToken ct) =>
        await skills.ViewAsync((await ManagedAsync(scope, ct)).Scope, skill, origin, ct) ?? throw new EntityNotFoundException($"There's no skill \"{skill}\" here.");

    [HttpGet("{skill}/history")]
    public async Task<List<AgentSkillCommitDto>> History(string scope, string skill, CancellationToken ct) =>
        await sources.HistoryAsync((await ManagedAsync(scope, ct)).Scope, skill, ct);

    /// <summary>Runs the skill once as you, in the scope (its models and limits), with this input; nothing is changed.</summary>
    [HttpPost("{skill}/try")]
    public async Task<AgentSkillRunResult> Try(string scope, string skill, [FromBody] AgentSkillTryInput input, CancellationToken ct)
    {
        (AgentActor actor, Guid id) = await ManagedAsync(scope, ct);
        return await SkillHttp.RefusedAsHttp(() => skills.RunAsync(new AgentSkillRunRequest(actor.Id, id, skill, input.Input, input.ItemId, "try", input.Version), ct));
    }

    [HttpPost("{skill}/test")]
    public async Task<AgentSkillTestReportDto> Test(string scope, string skill, [FromBody] AgentSkillTestInput input, CancellationToken ct)
    {
        (AgentActor actor, Guid id) = await ManagedAsync(scope, ct);
        return await SkillHttp.RefusedAsHttp(() => skills.TestAsync(actor.Id, id, skill, input.Version, ct));
    }

    [HttpGet("{skill}/runs")]
    public async Task<List<AgentSkillRunDto>> Runs(string scope, string skill, CancellationToken ct) =>
        await skills.RunsAsync((await ManagedAsync(scope, ct)).Scope, skill, ct);

    /// <summary>The caller and the scope's id, when the caller administers the scope.</summary>
    private async Task<(AgentActor Actor, Guid Scope)> ManagedAsync(string scope, CancellationToken ct)
    {
        AgentActor actor = await CallerAsync(ct);
        AgentScopeRef found = await HttpContext.RequestServices.GetRequiredService<IAgentScopes>().FindAsync(actor, scope, ct)
            ?? throw new EntityNotFoundException($"There's no scope \"{scope}\".");
        return await HttpContext.RequestServices.GetRequiredService<IAgentRights>().ManagesScopeAsync(actor, found.Id, ct)
            ? (actor, found.Id)
            : throw new UserFriendlyException($"Only {found.Key}'s admins manage its skills.", AgentErrorCodes.Forbidden);
    }
}

/// <summary>A skill's refusal as an HTTP error: 429 for a limit, 400 for the rest, with the refusal's code in the details.</summary>
internal static class SkillHttp
{
    public static async Task<T> RefusedAsHttp<T>(Func<Task<T>> work)
    {
        try
        {
            return await work();
        }
        catch (AgentSkillRefusedException ex)
        {
            throw new UserFriendlyException(ex.Message, ex.Code == "over_limit" ? AgentErrorCodes.TooManyRequests : AgentErrorCodes.SkillRefused, ex.Code);
        }
    }
}
