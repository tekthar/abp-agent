namespace AbpAgent;

/// <summary>The agents' error codes, which a host answers with their HTTP status.</summary>
public static class AgentErrorCodes
{
    /// <summary>The actor may not do this. 403.</summary>
    public const string Forbidden = "AbpAgent:Forbidden";

    /// <summary>The run is still going, or someone else changed it first. 409.</summary>
    public const string Conflict = "AbpAgent:Conflict";

    /// <summary>A limit is reached (a skill's run over the site's AI limits). 429.</summary>
    public const string TooManyRequests = "AbpAgent:TooManyRequests";

    /// <summary>A skill's run was refused (no such skill, bad input, bad output, a tool gone); the message says why. 400.</summary>
    public const string SkillRefused = "AbpAgent:SkillRefused";
}
