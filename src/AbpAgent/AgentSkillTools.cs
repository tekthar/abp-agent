using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using Volo.Abp.DependencyInjection;

namespace AbpAgent;

/// <summary>
/// The skills in effect where a run works, offered to its agent as tools (ADR 0002): <c>skill__{key}</c>, off until the
/// agent's manager turns one on, a read whose answer counts as outside content. A skill runs as the person who started the
/// run, in the run's scope. A host whose own tools already offer a name keeps its own.
/// </summary>
public sealed class AgentSkillTools(AgentSkills skills, IOptions<AgentSkillOptions> options) : ITransientDependency
{
    public const string Prefix = "skill__";

    // The tools this made, by reference: a host that offers skill__ names of its own keeps running them itself.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<AgentTool, object> Made = [];

    /// <summary>Whether the tool is one of these, as <see cref="ForScopeAsync"/> made it.</summary>
    public static bool Owns(AgentTool tool) => Made.TryGetValue(tool, out _);

    /// <summary>The skills in effect in the scope, as tools, but those whose names the host's tools have.</summary>
    public async Task<IReadOnlyList<AgentTool>> ForScopeAsync(Guid scopeId, IEnumerable<AgentTool> host, CancellationToken cancellationToken)
    {
        if (!options.Value.OfferToAgents)
        {
            return [];
        }

        HashSet<string> taken = [.. host.Select(t => t.Name)];
        List<AgentTool> tools = [];
        foreach (AgentSkillInfo info in await skills.ListAsync(scopeId, cancellationToken))
        {
            string name = Prefix + info.Key;
            if (name.Length > 64 || taken.Contains(name) || await skills.GetAsync(scopeId, info.Key, cancellationToken) is not { } detail)
            {
                continue;
            }

            JsonObject schema = detail.InputSchema?.DeepClone() as JsonObject ?? new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject { ["request"] = new JsonObject { ["type"] = "string", ["description"] = "What to ask the skill." } },
            };
            AgentTool tool = new(name, info.Name, $"{info.Description} (A skill: it reads only, and answers with what it found.)",
                JsonSerializer.SerializeToElement(schema), ReadsOnly: true, FromPlugin: false, AgentToolReach.Outside) { OptIn = true };
            Made.AddOrUpdate(tool, Prefix);
            tools.Add(tool);
        }

        return tools;
    }

    /// <summary>Runs the skill as the person behind the run, in its scope; a refusal comes back as an error result.</summary>
    public async Task<AgentToolResult> RunAsync(string name, JsonElement input, AgentActing acting, CancellationToken cancellationToken)
    {
        try
        {
            AgentSkillRunResult result = await skills.RunAsync(new AgentSkillRunRequest(acting.ActorId, acting.ScopeId, name[Prefix.Length..],
                JsonNode.Parse(input.GetRawText()), Caller: $"agent:{acting.AgentId}"), cancellationToken);
            return new AgentToolResult(result.Output?.ToJsonString() ?? result.Text, false);
        }
        catch (AgentSkillRefusedException ex)
        {
            return new AgentToolResult($"{ex.Code}: {ex.Message}", true);
        }
    }
}
