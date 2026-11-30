using Volo.Abp.Domain.Entities;

namespace AbpAgent;

/// <summary>
/// Where a scope's skills come from (ADR 0002): a repository's address, the connection that signs in to it (none for a
/// public one), a branch and a folder; the site's (no scope) or a scope's. Each has its own mirror, named by its id.
/// </summary>
public class AgentSkillSource : Entity<Guid>
{
    protected AgentSkillSource()
    {
    }

    public AgentSkillSource(Guid id, Guid? scopeId) : base(id)
    {
        ScopeId = scopeId;
        CreatedAt = DateTime.UtcNow;
    }

    public Guid? ScopeId { get; private set; }
    public string Address { get; set; } = "";
    public Guid? ConnectionId { get; set; }
    public string Branch { get; set; } = "main";
    public string Folder { get; set; } = "skills";

    /// <summary>The branch's commit the skills were last read at.</summary>
    public string? Commit { get; set; }

    /// <summary>When a new commit was last read.</summary>
    public DateTime? SyncedAt { get; set; }

    /// <summary>When it was last fetched, whatever came of it.</summary>
    public DateTime? TriedAt { get; set; }

    /// <summary>Why the last fetch or read failed; the skills stay as they were.</summary>
    public string? Error { get; set; }

    public DateTime CreatedAt { get; private set; }

    /// <summary>The mirror's name in the host's git.</summary>
    public string Mirror => MirrorOf(Id);

    public static string MirrorOf(Guid sourceId) => $"skills-{sourceId:N}";
}

/// <summary>
/// A skill as a source last read it: its last good version (the commit that last changed its folder, and the folder's
/// tree), parsed; and, when a later commit broke it, the problem and that commit. A skill never good isn't in effect.
/// </summary>
public class AgentSkill : Entity<Guid>
{
    protected AgentSkill()
    {
    }

    public AgentSkill(Guid id, Guid sourceId, Guid? scopeId, string key) : base(id)
    {
        SourceId = sourceId;
        ScopeId = scopeId;
        Key = key;
    }

    public Guid SourceId { get; private set; }
    public Guid? ScopeId { get; private set; }
    public string Key { get; private set; } = "";

    /// <summary>Whether it has a good version (the fields below are it).</summary>
    public bool Valid { get; set; }

    public string? Commit { get; set; }
    public string? Tree { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string? Emoji { get; set; }

    /// <summary>Its names in other languages, as JSON.</summary>
    public string Localized { get; set; } = "{}";

    public string Instructions { get; set; } = "";
    public string? Model { get; set; }
    public List<string> Tools { get; set; } = [];
    public string? InputSchema { get; set; }
    public string? OutputSchema { get; set; }

    /// <summary>Its examples and references, as JSON.</summary>
    public string Examples { get; set; } = "[]";

    public string References { get; set; } = "[]";

    /// <summary>Why the newest commit's version can't be used, and that commit; null when it's fine.</summary>
    public string? Problem { get; set; }

    public string? ProblemCommit { get; set; }

    public DateTime UpdatedAt { get; set; }
}

/// <summary>
/// A skill's run (ADR 0002): who, where, the item, what asked, the skill's origin and commit, how it went, what it cost.
/// Not its input or output: those stay with whoever asked.
/// </summary>
public class AgentSkillRun : Entity<Guid>
{
    protected AgentSkillRun()
    {
    }

    public AgentSkillRun(Guid id) : base(id)
    {
    }

    public DateTime At { get; set; }
    public Guid AccountId { get; set; }
    public Guid? ScopeId { get; set; }
    public Guid? ItemId { get; set; }
    public string Key { get; set; } = "";
    public string Origin { get; set; } = "";
    public string? Commit { get; set; }

    /// <summary>What asked: <c>try</c>, <c>test:{example}</c>, <c>agent:{id}</c>, a host's purpose.</summary>
    public string Caller { get; set; } = "";

    /// <summary><c>ok</c>, or the refusal's code (<c>bad_input</c>, <c>bad_output</c>, <c>over_limit</c>...).</summary>
    public string Outcome { get; set; } = "";

    public string? Error { get; set; }
    public int DurationMs { get; set; }
    public int InputTokens { get; set; }
    public int OutputTokens { get; set; }
    public decimal Cost { get; set; }
    public int ToolCalls { get; set; }
}

/// <summary>A scope's skills settings, a site admin's: whether it may have a repository of its own. No row: it may not.</summary>
public class AgentSkillScope
{
    protected AgentSkillScope()
    {
    }

    public AgentSkillScope(Guid scopeId) => ScopeId = scopeId;

    public Guid ScopeId { get; private set; }
    public bool OwnSkills { get; set; }
    public Guid? UpdatedBy { get; set; }
    public DateTime UpdatedAt { get; set; }
}
