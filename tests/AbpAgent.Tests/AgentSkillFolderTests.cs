using System.Text.Json.Nodes;

namespace AbpAgent.Tests;

/// <summary>Skill folders (ADR 0002): read and checked the same way from a repository and from the host.</summary>
public class AgentSkillFolderTests
{
    private const string Output = """{"type":"object","required":["priority"],"properties":{"priority":{"enum":["low","high"]}}}""";

    private static bool? Tools(string name) => name switch
    {
        "search_records" => true,
        "create_record" => false,
        _ => null,
    };

    private static Dictionary<string, string> Folder(string skillMd, params (string Path, string Text)[] more)
    {
        Dictionary<string, string> files = new() { ["SKILL.md"] = skillMd };
        foreach ((string path, string text) in more)
        {
            files[path] = text;
        }

        return files;
    }

    private static string Md(string front, string body = "Do the thing.") => $"---\n{front}\n---\n\n{body}\n";

    [Fact]
    public void A_folder_becomes_a_skill_with_its_schemas_examples_and_references()
    {
        AgentParsedSkill skill = AgentSkillFolders.Parse("triage", Folder(
            Md("name: triage\ndescription: |\n  Sorts a request:\n  its priority.\nmodel: fast\nallowed-tools:\n  - search_records\nen_name: Triage\nar_name: فرز\nemoji: \"🔎\"", "Read it.\n\nDecide."),
            ("output.schema.json", Output),
            ("examples/outage.json", """{"input":{"title":"Down"},"output":{"priority":"high"}}"""),
            ("references/policy.md", "Outages are high."),
            ("references/logo.png", "binary, left out"),
            ("notes.txt", "not read")), Tools);

        Assert.Equal(("Triage", "Sorts a request:\nits priority.", "fast", "🔎"), (skill.Name, skill.Description, skill.Model, skill.Emoji));
        Assert.Equal(["search_records"], skill.Tools);
        Assert.Equal("Read it.\n\nDecide.", skill.Instructions);
        Assert.Equal("فرز", skill.Localized["ar"].Name);
        Assert.Equal(("outage", "schema"), (skill.Examples.Single().Name, skill.Examples.Single().Match));
        Assert.Equal(["references/policy.md"], skill.References.Select(r => r.Path));
        Assert.NotNull(skill.OutputSchema);
    }

    [Theory]
    [InlineData("name: other\ndescription: x", "has to be the folder's name")]
    [InlineData("name: triage", "needs a description")]
    [InlineData("name: triage\ndescription: x\nallowed-tools: create_record", "changes things")]
    [InlineData("name: triage\ndescription: x\nallowed-tools: [search_records, make_coffee]", "isn't in the catalog")]
    [InlineData("name: triage\ndescription: x\nallowed-tools: [mcp__docs__delete_page]", "allowed from an MCP server")]
    [InlineData("name: triage\ndescription: x\nmodel: \"--rm -rf\"", "isn't a model alias")]
    public void A_folder_that_breaks_a_rule_says_which(string front, string problem)
    {
        AgentSkillProblem error = Assert.Throws<AgentSkillProblem>(() => AgentSkillFolders.Parse("triage", Folder(Md(front)), Tools));
        Assert.Contains(problem, error.Message);
    }

    [Fact]
    public void Bad_schemas_and_examples_are_refused_with_the_file_named()
    {
        string md = Md("name: triage\ndescription: x");
        Assert.Contains("output.schema.json isn't JSON",
            Assert.Throws<AgentSkillProblem>(() => AgentSkillFolders.Parse("triage", Folder(md, ("output.schema.json", "{ no")), Tools)).Message);
        Assert.Contains("has to be a JSON object",
            Assert.Throws<AgentSkillProblem>(() => AgentSkillFolders.Parse("triage", Folder(md, ("input.schema.json", "[1]")), Tools)).Message);
        Assert.Contains("doesn't meet output.schema.json", Assert.Throws<AgentSkillProblem>(() => AgentSkillFolders.Parse("triage",
            Folder(md, ("output.schema.json", Output), ("examples/a.json", """{"input":{},"output":{"priority":"urgent"}}""")), Tools)).Message);
        Assert.Contains("a fields match names its fields", Assert.Throws<AgentSkillProblem>(() => AgentSkillFolders.Parse("triage",
            Folder(md, ("examples/a.json", """{"input":{},"output":{},"match":"fields"}""")), Tools)).Message);
        Assert.Contains("isn't a skill's folder name", Assert.Throws<AgentSkillProblem>(() => AgentSkillFolders.Parse("Triage", Folder(md), Tools)).Message);
        Assert.Contains("no SKILL.md", Assert.Throws<AgentSkillProblem>(() => AgentSkillFolders.Parse("triage", new Dictionary<string, string>(), Tools)).Message);
    }

    [Fact]
    public void An_answer_is_checked_against_the_schema_with_the_reason()
    {
        JsonObject schema = JsonNode.Parse(Output)!.AsObject();

        Assert.True(AgentSkillFolders.Check(schema, JsonNode.Parse("""{"priority":"high"}""")).Valid);
        (bool valid, string? reason) = AgentSkillFolders.Check(schema, JsonNode.Parse("""{"priority":"urgent"}"""));
        Assert.False(valid);
        Assert.Contains("/priority", reason);
    }

    [Theory]
    [InlineData("main", true)]
    [InlineData("feature/skills-2", true)]
    [InlineData("abc1234", true)]
    [InlineData("../main", false)]
    [InlineData("-x", false)]
    [InlineData("main.lock", false)]
    public void Refs_are_checked_before_the_hosts_git_sees_them(string name, bool fine) => Assert.Equal(fine, AgentRepositoryNames.IsRefName(name));

    [Theory]
    [InlineData("", true)]
    [InlineData("skills", true)]
    [InlineData("a/b c", true)]
    [InlineData("../etc", false)]
    [InlineData("/abs", false)]
    public void Folders_are_relative(string folder, bool fine) => Assert.Equal(fine, AgentRepositoryNames.IsFolder(folder));
}
