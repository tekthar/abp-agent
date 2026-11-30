using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Json.Schema;

namespace AbpAgent;

/// <summary>A skill's name and description in one language.</summary>
public sealed record AgentSkillLocalized(string? Name, string? Description);

/// <summary>An example, which is also a test: an input, the output it should give, and how the two are compared.</summary>
public sealed record AgentSkillExample(string Name, JsonNode? Input, JsonNode? Output, string Match, IReadOnlyList<string> Fields);

/// <summary>A text file the model gets as context, by its path inside the skill's folder.</summary>
public sealed record AgentSkillReference(string Path, string Text);

/// <summary>A skill read from its folder and checked (ADR 0002): everything it is, but where it comes from.</summary>
public sealed record AgentParsedSkill(
    string Key, string Name, string Description, string? Emoji, Dictionary<string, AgentSkillLocalized> Localized, string Instructions, string? Model,
    List<string> Tools, JsonObject? InputSchema, JsonObject? OutputSchema, List<AgentSkillExample> Examples, List<AgentSkillReference> References);

/// <summary>Why a skill folder can't be used, in words for whoever fixes it.</summary>
public sealed class AgentSkillProblem(string message) : Exception(message);

/// <summary>
/// A skill folder (ADR 0002), read and checked the same way from a repository and from the host:
/// <code>
/// SKILL.md             frontmatter (name, description, model, allowed-tools, {lang}_name...), then the instructions
/// input.schema.json    what a caller passes (optional)
/// output.schema.json   what it gives back, checked (optional: without it, it answers in words)
/// examples/*.json      { "input", "output", "match": "exact" | "schema" | "fields", "fields": [...] }: its tests
/// references/*         text files given to the model as context
/// </code>
/// Anything else in the folder is left alone. A problem is said in words, for whoever fixes the repository.
/// </summary>
public static partial class AgentSkillFolders
{
    public const long MaxSkillMd = 100 * 1024;
    public const long MaxFile = 256 * 1024;
    public const long MaxFolder = 1024 * 1024;
    public const int MaxExamples = 50;
    public const int MaxReferences = 20;

    /// <summary>How an outside server's tool is named (<c>mcp__{server}__{tool}</c>).</summary>
    public const string OutsidePrefix = "mcp__";

    private const int RegexTimeout = 1000;

    private static readonly string[] ReferenceExtensions = [".md", ".txt", ".json", ".csv", ".yaml", ".yml", ".html", ".xml"];

    /// <summary>Whether a folder's name is a skill's key: lowercase letters, digits and dashes, at most 64.</summary>
    public static bool IsKey(string? key) => key is not null && Key().IsMatch(key);

    /// <summary>Whether a file in a skill's folder is one it uses: SKILL.md, the schemas, the examples and the references.</summary>
    public static bool IsUsed(string path) => path is "SKILL.md" or "input.schema.json" or "output.schema.json"
        || path.StartsWith("examples/", StringComparison.Ordinal) && path.EndsWith(".json", StringComparison.Ordinal)
        || path.StartsWith("references/", StringComparison.Ordinal);

    /// <summary>
    /// Reads and checks a folder's files (paths inside it, with their text). <paramref name="readOnlyTool"/> says whether a
    /// tool is offered and only reads: null for unknown, false for one that changes things.
    /// </summary>
    public static AgentParsedSkill Parse(string key, IReadOnlyDictionary<string, string> files, Func<string, bool?> readOnlyTool)
    {
        if (!IsKey(key))
        {
            throw new AgentSkillProblem($"\"{key}\" isn't a skill's folder name: lowercase letters, digits and dashes, at most 64.");
        }

        if (!files.TryGetValue("SKILL.md", out string? text))
        {
            throw new AgentSkillProblem("It has no SKILL.md.");
        }

        (Dictionary<string, string> fields, string instructions) = Frontmatter(text);
        string name = fields.GetValueOrDefault("name") ?? "";
        if (name != key)
        {
            throw new AgentSkillProblem($"SKILL.md's name is \"{name}\": it has to be the folder's name, \"{key}\".");
        }

        string description = fields.GetValueOrDefault("description") ?? "";
        if (description.Length is 0 or > 1024)
        {
            throw new AgentSkillProblem("SKILL.md needs a description (at most 1,024 characters): what the skill does and when to use it.");
        }

        if (instructions.Length == 0)
        {
            throw new AgentSkillProblem("SKILL.md has no instructions after its frontmatter.");
        }

        string? model = fields.GetValueOrDefault("model") is { Length: > 0 } m ? m : null;
        if (model is not null && !Model().IsMatch(model))
        {
            throw new AgentSkillProblem($"\"{model}\" isn't a model alias (fast, smart...) or a model's id.");
        }

        List<string> tools = [.. Words(fields.GetValueOrDefault("allowed-tools") ?? "")];
        foreach (string tool in tools)
        {
            switch (readOnlyTool(tool))
            {
                case null when tool.StartsWith(OutsidePrefix, StringComparison.Ordinal):
                    throw new AgentSkillProblem($"The tool \"{tool}\" isn't one an admin has allowed from an MCP server here.");
                case null:
                    throw new AgentSkillProblem($"The tool \"{tool}\" isn't in the catalog.");
                case false:
                    throw new AgentSkillProblem($"The tool \"{tool}\" changes things; a skill may only use tools that read.");
            }
        }

        JsonObject? input = Schema(files, "input.schema.json");
        JsonObject? output = Schema(files, "output.schema.json");
        List<AgentSkillExample> examples = [];
        foreach ((string path, string json) in files.Where(f => f.Key.StartsWith("examples/", StringComparison.Ordinal) && f.Key.EndsWith(".json", StringComparison.Ordinal))
                     .OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            examples.Add(Example(path, json, output));
        }

        if (examples.Count > MaxExamples)
        {
            throw new AgentSkillProblem($"It has {examples.Count} examples; at most {MaxExamples}.");
        }

        List<AgentSkillReference> references = [.. files.Where(f => f.Key.StartsWith("references/", StringComparison.Ordinal)
                && ReferenceExtensions.Contains(Path.GetExtension(f.Key).ToLowerInvariant()))
            .OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => new AgentSkillReference(f.Key, f.Value))];
        if (references.Count > MaxReferences)
        {
            throw new AgentSkillProblem($"It has {references.Count} reference files; at most {MaxReferences}.");
        }

        Dictionary<string, AgentSkillLocalized> localized = new(StringComparer.Ordinal);
        foreach (string lang in fields.Keys.Select(k => LocalizedField().Match(k)).Where(x => x.Success).Select(x => x.Groups[1].Value).Distinct())
        {
            localized[lang] = new AgentSkillLocalized(fields.GetValueOrDefault($"{lang}_name"), fields.GetValueOrDefault($"{lang}_description"));
        }

        string display = localized.GetValueOrDefault("en")?.Name ?? fields.GetValueOrDefault("title") ?? key;
        return new AgentParsedSkill(key, display, description, fields.GetValueOrDefault("emoji"), localized, instructions, model, tools, input, output, examples,
            references);
    }

    /// <summary>Whether a value meets a schema, and if not, the first few reasons.</summary>
    public static (bool Valid, string? Reason) Check(JsonObject schema, JsonNode? value)
    {
        JsonSchema built = Build(schema.ToJsonString(), "schema");
        EvaluationResults results = built.Evaluate(JsonSerializer.SerializeToElement(value), new EvaluationOptions { OutputFormat = OutputFormat.List });
        if (results.IsValid)
        {
            return (true, null);
        }

        IEnumerable<string> reasons = (results.Details ?? []).Where(d => d.Errors is { Count: > 0 })
            .SelectMany(d => d.Errors!.Select(e => $"{(d.InstanceLocation.ToString() is { Length: > 0 } at ? at : "/")}: {e.Value}")).Take(3);
        return (false, string.Join("; ", reasons) is { Length: > 0 } said ? said : "it doesn't meet the schema");
    }

    /// <summary>The frontmatter's top-level fields (plain, quoted, or <c>|</c> and <c>&gt;</c> blocks) and the instructions after it.</summary>
    public static (Dictionary<string, string> Fields, string Body) Frontmatter(string text)
    {
        text = text.Replace("\r\n", "\n");
        if (!text.StartsWith("---\n", StringComparison.Ordinal) || text.IndexOf("\n---", 3, StringComparison.Ordinal) is var end && end < 0)
        {
            throw new AgentSkillProblem("SKILL.md has to start with a frontmatter block between --- lines.");
        }

        Dictionary<string, string> fields = new(StringComparer.Ordinal);
        string[] lines = text[4..end].Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            Match field = Field().Match(lines[i]);
            if (!field.Success)
            {
                continue;
            }

            string key = field.Groups[1].Value, value = field.Groups[2].Value.Trim();
            if (value is "|" or ">" or "|-" or ">-")
            {
                List<string> block = [];
                while (i + 1 < lines.Length && (lines[i + 1].StartsWith(' ') || lines[i + 1].Length == 0))
                {
                    block.Add(lines[++i].Trim());
                }

                value = value.StartsWith('|') ? string.Join("\n", block).Trim() : string.Join(" ", block.Where(b => b.Length > 0));
            }
            else if (value.Length == 0 && i + 1 < lines.Length && lines[i + 1].TrimStart().StartsWith("- ", StringComparison.Ordinal))
            {
                // A list, one item a line.
                List<string> items = [];
                while (i + 1 < lines.Length && lines[i + 1].TrimStart().StartsWith("- ", StringComparison.Ordinal))
                {
                    items.Add(Unquote(lines[++i].TrimStart()[2..].Trim()));
                }

                value = string.Join(" ", items);
            }
            else
            {
                value = Unquote(value);
            }

            fields[key] = value;
        }

        string body = text[(end + 4)..];
        body = body.StartsWith('-') ? body.TrimStart('-') : body;
        return (fields, body.Trim());
    }

    private static string Unquote(string value) =>
        value.Length >= 2 && (value[0] == '"' && value[^1] == '"' || value[0] == '\'' && value[^1] == '\'') ? value[1..^1].Replace("\\\"", "\"") : value;

    /// <summary>A list's words: "a b", "a, b" or "[a, b]".</summary>
    private static IEnumerable<string> Words(string value) =>
        value.Trim().TrimStart('[').TrimEnd(']').Split([' ', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(Unquote).Distinct();

    private static JsonObject? Schema(IReadOnlyDictionary<string, string> files, string path)
    {
        if (!files.TryGetValue(path, out string? json))
        {
            return null;
        }

        JsonNode? node;
        try
        {
            node = JsonNode.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new AgentSkillProblem($"{path} isn't JSON: {ex.Message}");
        }

        if (node is not JsonObject schema)
        {
            throw new AgentSkillProblem($"{path} has to be a JSON object (a JSON Schema).");
        }

        Build(json, path);
        return schema;
    }

    private static JsonSchema Build(string json, string path)
    {
        try
        {
            // Each schema on its own, so one skill's $id can't stand in for another's.
            return JsonSchema.FromText(json, new BuildOptions { SchemaRegistry = new SchemaRegistry() });
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException or JsonSchemaException or RefResolutionException)
        {
            throw new AgentSkillProblem($"{path} isn't a JSON Schema that can be used here: {ex.Message}");
        }
    }

    private static AgentSkillExample Example(string path, string json, JsonObject? output)
    {
        JsonObject example;
        try
        {
            example = JsonNode.Parse(json) as JsonObject ?? throw new AgentSkillProblem($"{path} has to be a JSON object with input and output.");
        }
        catch (JsonException ex)
        {
            throw new AgentSkillProblem($"{path} isn't JSON: {ex.Message}");
        }

        string match = (string?)example["match"] ?? (output is null ? "exact" : "schema");
        if (match is not ("exact" or "schema" or "fields"))
        {
            throw new AgentSkillProblem($"{path}: match is exact, schema or fields.");
        }

        List<string> fields = example["fields"] is JsonArray list ? [.. list.Select(f => (string?)f).OfType<string>()] : [];
        if (match == "fields" && fields.Count == 0)
        {
            throw new AgentSkillProblem($"{path}: a fields match names its fields.");
        }

        if (match == "schema" && output is null)
        {
            throw new AgentSkillProblem($"{path}: a schema match needs output.schema.json.");
        }

        if (output is not null && example["output"] is { } expected && Check(output, expected) is (false, var reason))
        {
            throw new AgentSkillProblem($"{path}: its expected output doesn't meet output.schema.json ({reason}).");
        }

        return new AgentSkillExample(Path.GetFileNameWithoutExtension(path), example["input"]?.DeepClone(), example["output"]?.DeepClone(), match, fields);
    }

    [GeneratedRegex(@"^[a-z0-9][a-z0-9-]{0,63}$", RegexOptions.None, RegexTimeout)]
    private static partial Regex Key();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._:/-]{0,99}$", RegexOptions.None, RegexTimeout)]
    private static partial Regex Model();

    [GeneratedRegex(@"^([A-Za-z][\w-]*)\s*:\s*(.*)$", RegexOptions.None, RegexTimeout)]
    private static partial Regex Field();

    [GeneratedRegex(@"^([a-z]{2}(?:-[A-Za-z]{2})?)_(?:name|description)$", RegexOptions.None, RegexTimeout)]
    private static partial Regex LocalizedField();
}

/// <summary>What a repository's refs and folders may be, as skills read them: checked before the host's git sees them.</summary>
public static partial class AgentRepositoryNames
{
    /// <summary>A branch, a tag or a short or whole hash: letters, digits, <c>._/-</c>, no <c>..</c>, at most 200.</summary>
    public static bool IsRefName(string? name) => name is { Length: > 0 and <= 200 } && RefName().IsMatch(name) && !name.Contains("..", StringComparison.Ordinal)
        && !name.EndsWith(".lock", StringComparison.Ordinal) && !name.EndsWith('/') && !name.EndsWith('.');

    /// <summary>A folder inside a repository: relative, no <c>..</c>, or empty for the root.</summary>
    public static bool IsFolder(string? folder) => folder is not null && folder.Length <= 200
        && (folder.Length == 0 || FolderName().IsMatch(folder) && !folder.Split('/').Any(s => s is "." or ".."));

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._/-]*$", RegexOptions.None, 1000)]
    private static partial Regex RefName();

    [GeneratedRegex(@"^[A-Za-z0-9._][A-Za-z0-9 ._/-]*$", RegexOptions.None, 1000)]
    private static partial Regex FolderName();
}
