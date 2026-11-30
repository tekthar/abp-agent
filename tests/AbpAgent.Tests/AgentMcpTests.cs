using System.Reflection;
using System.Text.Json;
using AbpAgent.Mcp;

namespace AbpAgent.Tests;

/// <summary>AbpAgent.Mcp (ADR 0003): names, what an outside tool may do for an agent, and a wrapper that forwards everything.</summary>
public class AgentMcpTests
{
    private static readonly JsonElement Schema = JsonSerializer.SerializeToElement(new { type = "object" });

    [Fact]
    public void The_wrapper_forwards_every_member_of_IAgentTools_defaults_included()
    {
        // A default member the wrapper doesn't declare would answer with the interface's default, not the host's.
        InterfaceMapping map = typeof(AgentToolsWithMcp).GetInterfaceMap(typeof(IAgentTools));
        Assert.All(map.TargetMethods, m => Assert.True(m.DeclaringType == typeof(AgentToolsWithMcp), $"{m.Name} isn't forwarded to the host"));
    }

    [Theory]
    [InlineData("docs", true)]
    [InlineData("a1_b2", true)]
    [InlineData("Docs", false)]
    [InlineData("1docs", false)]
    [InlineData("docs-x", false)]
    [InlineData("abcdefghijklmnopqrstu", false)]
    public void A_prefix_is_lowercase_letters_digits_and_underscores(string prefix, bool fine) => Assert.Equal(fine, AgentMcpNames.IsServerPrefix(prefix));

    [Fact]
    public void A_tools_full_name_fits_a_models_names()
    {
        Assert.Equal("mcp__docs__search_docs", AgentMcpNames.Full("docs", "search_docs"));
        Assert.Equal("mcp__docs__a_b_c", AgentMcpNames.Full("docs", "a.b c"));
        Assert.Equal(64, AgentMcpNames.Full("docs", new string('x', 100)).Length);
        Assert.True(AgentMcpNames.IsOutside("mcp__docs__x"));
        Assert.False(AgentMcpNames.IsOutside("get_ticket"));
    }

    [Theory]
    // read-only, allowed, each person: it runs, reading within what the person may.
    [InlineData(true, true, true, true, false, false, false, AgentToolReach.Outside)]
    // read-only, allowed, one account: a change by the agent's settings, never "Always", not off.
    [InlineData(true, true, false, false, true, false, false, AgentToolReach.Items)]
    // read-only, not allowed: a change elsewhere, off until turned on, asking every time.
    [InlineData(true, false, true, false, true, true, true, AgentToolReach.Outside)]
    // anything else: the same.
    [InlineData(false, false, false, false, true, true, true, AgentToolReach.Items)]
    public void An_outside_tool_is_what_its_server_says_and_its_admin_allowed(bool readOnly, bool allowed, bool eachPerson, bool reads, bool fromPlugin, bool alwaysAsks,
        bool optIn, AgentToolReach reach)
    {
        AgentTool tool = AgentToolsWithMcp.ForAgent(new AgentMcpAgentTool("mcp__docs__x", "X", "Does x.", Schema, Guid.NewGuid(), "Docs", "x", readOnly, allowed, eachPerson));
        Assert.Equal((reads, fromPlugin, alwaysAsks, optIn, reach), (tool.ReadsOnly, tool.FromPlugin, tool.AlwaysAsks, tool.OptIn, tool.Reach));
        Assert.Contains("an outside server", tool.Description);
    }
}
