using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace AbpAgent.Host.Tests;

/// <summary>
/// Skills on the sample help desk (ADR 0002): a site's repository read and synced through the host's git (here a fake),
/// a skill tried and tested with the scripted model and the desk's read-only tools, a newer commit that breaks one, a
/// desk let to have its own repository whose skill wins there, the host's own skills last, and refusals as HTTP errors.
/// Needs Postgres, as <see cref="AgentsAloneTests"/> does.
/// </summary>
[Collection(HostCollection.Name)]
public sealed class SkillsTests : IAsyncLifetime
{
    private static readonly string Server =
        Environment.GetEnvironmentVariable("ABPAGENT_TEST_POSTGRES") is { Length: > 0 } server ? server : "Host=localhost;Port=5432;Username=postgres;Password=postgres";

    private const string Admin = "00000000-0000-0000-0000-0000000000a1";
    private const string Ben = "00000000-0000-0000-0000-0000000000b1";
    private const string SiteRepo = "https://git.example/site/skills";
    private const string DeskRepo = "https://git.example/desk/skills";
    private const string Output = """{"type":"object","required":["priority"],"properties":{"priority":{"enum":["low","high"]}}}""";

    private readonly string _database = "agents_skills_" + Guid.NewGuid().ToString("N")[..12];
    private readonly FakeRepositories _git = new();
    private WebApplicationFactory<Program>? _factory;

    public Task InitializeAsync()
    {
        Environment.SetEnvironmentVariable("ConnectionStrings__Default", $"{Server};Database={_database}");
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(host => host.ConfigureTestServices(services =>
        {
            services.AddSingleton<IAgentSkillRepositories>(_git);
            services.AddSingleton<IAgentSkillBundles>(new HostSkills());
        }));
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }

        NpgsqlConnection.ClearAllPools();
        await using NpgsqlConnection connection = new($"{Server};Database=postgres");
        await connection.OpenAsync();
        await using NpgsqlCommand drop = new($"DROP DATABASE IF EXISTS \"{_database}\" WITH (FORCE)", connection);
        await drop.ExecuteNonQueryAsync();
    }

    private static string Triage(string description = "Sorts a ticket by priority.") => $$"""
        ---
        name: triage
        description: {{description}}
        allowed-tools: [get_ticket]
        ---

        Read the ticket, then say its priority.
        demo: get_ticket {"key":"DESK-1"}
        demo-answer: {"priority":"high"}
        """;

    private static Dictionary<string, string> SiteFiles(string? triage = null) => new()
    {
        ["skills/triage/SKILL.md"] = triage ?? Triage(),
        ["skills/triage/output.schema.json"] = Output,
        ["skills/triage/input.schema.json"] = """{"type":"object","required":["key"],"properties":{"key":{"type":"string"}}}""",
        ["skills/triage/examples/outage.json"] = """{"input":{"key":"DESK-1"},"output":{"priority":"high"},"match":"exact"}""",
        ["skills/writer/SKILL.md"] = "---\nname: writer\ndescription: Writes things.\nallowed-tools: [set_priority]\n---\n\nWrite.",
        ["README.md"] = "Not a skill.",
    };

    [Fact]
    public async Task A_sites_repository_is_read_tried_tested_and_its_runs_kept()
    {
        _git.Push(SiteRepo, SiteFiles());

        JsonElement scope = await SendAsync(HttpMethod.Put, "/api/agent/skills/source", Admin, new { address = SiteRepo, branch = "main", folder = "skills" });
        Assert.Equal(SiteRepo, scope.GetProperty("source").GetProperty("address").GetString());
        Assert.True(scope.GetProperty("source").GetProperty("error").ValueKind == JsonValueKind.Null, scope.ToString());
        JsonElement triage = Row(scope, "triage", "site");
        Assert.True(triage.GetProperty("inEffect").GetBoolean());
        Assert.True(triage.GetProperty("runnable").GetBoolean());
        // A skill that names a tool that writes is shown with why it can't be used.
        Assert.Contains("changes things", Row(scope, "writer", "site").GetProperty("problem").GetString());
        // The host's own skill comes last, by its origin.
        Assert.True(Row(scope, "summarize", "plugin:notes").GetProperty("inEffect").GetBoolean());

        JsonElement result = await SendAsync(HttpMethod.Post, "/api/agent/skills/triage/try", Admin, new { input = new { key = "DESK-1" } });
        Assert.Equal("high", result.GetProperty("output").GetProperty("priority").GetString());
        Assert.Equal(1, result.GetProperty("toolCalls").GetInt32());
        Assert.Equal("site", result.GetProperty("origin").GetString());

        JsonElement report = await SendAsync(HttpMethod.Post, "/api/agent/skills/triage/test", Admin, new { });
        Assert.Equal((1, 1), (report.GetProperty("passed").GetInt32(), report.GetProperty("total").GetInt32()));

        JsonElement runs = await SendAsync(HttpMethod.Get, "/api/agent/skills/triage/runs", Admin);
        Assert.Equal(["test:outage", "try"], runs.EnumerateArray().Select(r => r.GetProperty("caller").GetString()!).Order());
        Assert.All(runs.EnumerateArray(), r => Assert.Equal("ok", r.GetProperty("outcome").GetString()));

        JsonElement history = await SendAsync(HttpMethod.Get, "/api/agent/skills/triage/history", Admin);
        Assert.Equal(1, history.GetArrayLength());

        // An input that doesn't meet the input schema: refused, 400, with why.
        HttpResponseMessage bad = await RawAsync(HttpMethod.Post, "/api/agent/skills/triage/try", Admin, new { input = new { title = "No key" } });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Contains("bad_input", await bad.Content.ReadAsStringAsync());

        // Only a site admin manages the site's skills.
        Assert.Equal(HttpStatusCode.Forbidden, (await RawAsync(HttpMethod.Get, "/api/agent/skills", Ben)).StatusCode);
    }

    [Fact]
    public async Task A_newer_commit_that_breaks_a_skill_keeps_its_last_good_version()
    {
        _git.Push(SiteRepo, SiteFiles());
        await SendAsync(HttpMethod.Put, "/api/agent/skills/source", Admin, new { address = SiteRepo });
        string good = Row(await SendAsync(HttpMethod.Get, "/api/agent/skills", Admin), "triage", "site").GetProperty("commit").GetString()!;

        _git.Push(SiteRepo, SiteFiles(Triage(description: "")));
        JsonElement scope = await SendAsync(HttpMethod.Post, "/api/agent/skills/source/sync", Admin);
        JsonElement triage = Row(scope, "triage", "site");
        Assert.Equal(good, triage.GetProperty("commit").GetString());
        Assert.Contains("needs a description", triage.GetProperty("problem").GetString());
        Assert.True(triage.GetProperty("inEffect").GetBoolean());

        // The broken version can still be looked at by its commit: it's refused, with the problem.
        HttpResponseMessage at = await RawAsync(HttpMethod.Post, "/api/agent/skills/triage/try", Admin, new { input = new { key = "DESK-1" }, version = _git.Head(SiteRepo) });
        Assert.Equal(HttpStatusCode.BadRequest, at.StatusCode);
        Assert.Contains("needs a description", await at.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_scope_let_to_have_its_own_repository_has_its_skill_win_there()
    {
        _git.Push(SiteRepo, SiteFiles());
        _git.Push(DeskRepo, new Dictionary<string, string> { ["skills/triage/SKILL.md"] = Triage("The desk's own triage.") });
        await SendAsync(HttpMethod.Put, "/api/agent/skills/source", Admin, new { address = SiteRepo });

        // Not let yet: refused.
        Assert.Equal(HttpStatusCode.Forbidden, (await RawAsync(HttpMethod.Put, "/api/agent/scopes/DESK/skills/source", Admin, new { address = DeskRepo })).StatusCode);

        JsonElement allowed = await SendAsync(HttpMethod.Put, "/api/agent/skills/scopes/DESK", Admin, new { ownSkills = true });
        Assert.Equal("DESK", allowed.GetProperty("key").GetString());
        JsonElement scope = await SendAsync(HttpMethod.Put, "/api/agent/scopes/DESK/skills/source", Admin, new { address = DeskRepo });
        Assert.True(scope.GetProperty("allowed").GetBoolean());
        Assert.Equal(SiteRepo, scope.GetProperty("siteSource").GetProperty("address").GetString());
        Assert.Equal("The desk's own triage.", Row(scope, "triage", "scope").GetProperty("description").GetString());
        Assert.True(Row(scope, "triage", "scope").GetProperty("inEffect").GetBoolean());
        Assert.False(Row(scope, "triage", "site").GetProperty("inEffect").GetBoolean());

        // Stopped again: the desk's own is shown, not in effect, with why; the site's is back.
        await SendAsync(HttpMethod.Put, "/api/agent/skills/scopes/DESK", Admin, new { ownSkills = false });
        scope = await SendAsync(HttpMethod.Get, "/api/agent/scopes/DESK/skills", Admin);
        Assert.False(Row(scope, "triage", "scope").GetProperty("inEffect").GetBoolean());
        Assert.Contains("doesn't let", Row(scope, "triage", "scope").GetProperty("problem").GetString());
        Assert.True(Row(scope, "triage", "site").GetProperty("inEffect").GetBoolean());

        // A scope's skills are its admins'.
        Assert.Equal(HttpStatusCode.Forbidden, (await RawAsync(HttpMethod.Get, "/api/agent/scopes/DESK/skills", Ben)).StatusCode);
    }

    [Fact]
    public async Task A_repository_that_cant_be_fetched_changes_nothing_but_its_error()
    {
        _git.Push(SiteRepo, SiteFiles());
        await SendAsync(HttpMethod.Put, "/api/agent/skills/source", Admin, new { address = SiteRepo });
        _git.Unreachable = true;

        JsonElement scope = await SendAsync(HttpMethod.Post, "/api/agent/skills/source/sync", Admin);
        Assert.Equal("The repository can't be reached.", scope.GetProperty("source").GetProperty("error").GetString());
        Assert.True(Row(scope, "triage", "site").GetProperty("inEffect").GetBoolean());

        // An address the host won't fetch is refused before anything is kept.
        HttpResponseMessage refused = await RawAsync(HttpMethod.Put, "/api/agent/skills/source", Admin, new { address = "ftp://git.example/x" });
        Assert.False(refused.IsSuccessStatusCode);
        Assert.Contains("https", await refused.Content.ReadAsStringAsync());
        Assert.Equal(SiteRepo, (await SendAsync(HttpMethod.Get, "/api/agent/skills", Admin)).GetProperty("source").GetProperty("address").GetString());
    }

    private static JsonElement Row(JsonElement scope, string key, string origin) =>
        scope.GetProperty("skills").EnumerateArray().First(s => s.GetProperty("key").GetString() == key && s.GetProperty("origin").GetString() == origin);

    private async Task<HttpResponseMessage> RawAsync(HttpMethod method, string path, string account, object? body = null)
    {
        using HttpRequestMessage request = new(method, path);
        request.Headers.Add("X-Account", account);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return await _factory!.CreateClient().SendAsync(request);
    }

    private async Task<JsonElement> SendAsync(HttpMethod method, string path, string account, object? body = null)
    {
        HttpResponseMessage response = await RawAsync(method, path, account, body);
        string text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{method} {path}: {(int)response.StatusCode} {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    /// <summary>The host's own skills: one the sample's notes plugin would ship.</summary>
    private sealed class HostSkills : IAgentSkillBundles
    {
        public Task<IReadOnlyList<AgentSkillBundle>> ListAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<AgentSkillBundle>>(
        [
            new AgentSkillBundle("plugin:notes", [new AgentSkillFolder("summarize", new Dictionary<string, string>
            {
                ["SKILL.md"] = "---\nname: summarize\ndescription: Says a ticket in a line.\n---\n\nSay it in a line.\ndemo-answer: In short: printer on fire.",
            })]),
        ]);
    }

    /// <summary>
    /// Git as a host would give it, in memory: each address has commits (each the whole tree), newest last; a fetch copies
    /// them into the mirror; hashes are the content's, so an unchanged folder keeps its tree's.
    /// </summary>
    private sealed class FakeRepositories : IAgentSkillRepositories
    {
        private readonly Dictionary<string, List<(string Hash, Dictionary<string, string> Files)>> _remotes = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<(string Hash, Dictionary<string, string> Files)>> _mirrors = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _blobs = new(StringComparer.Ordinal);

        public bool Unreachable { get; set; }

        public void Push(string address, Dictionary<string, string> files)
        {
            lock (_remotes)
            {
                List<(string, Dictionary<string, string>)> commits = _remotes.TryGetValue(address, out var found) ? found : _remotes[address] = [];
                commits.Add((Hash($"{address}#{commits.Count}#{string.Join('|', files.OrderBy(f => f.Key).Select(f => f.Key + "=" + f.Value))}"), new(files)));
                foreach (string text in files.Values)
                {
                    _blobs[Hash(text)] = text;
                }
            }
        }

        public string Head(string address) => _remotes[address][^1].Hash;

        public string CheckAddress(string? address) =>
            address is { Length: > 0 } a && a.StartsWith("https://", StringComparison.Ordinal) ? a : throw new AgentRepositoryException("A repository's address is an https address.");

        public Task<AgentRepositoryConnection?> ConnectionAsync(Guid connectionId, CancellationToken cancellationToken) => Task.FromResult<AgentRepositoryConnection?>(null);

        public bool HasMirror(string mirror)
        {
            lock (_remotes)
            {
                return _mirrors.ContainsKey(mirror);
            }
        }

        public Task FetchAsync(string mirror, string address, Guid? connectionId, CancellationToken cancellationToken)
        {
            lock (_remotes)
            {
                if (Unreachable || !_remotes.TryGetValue(address, out var commits))
                {
                    throw new AgentRepositoryException("The repository can't be reached.");
                }

                _mirrors[mirror] = [.. commits];
            }

            return Task.CompletedTask;
        }

        public Task<string?> ResolveAsync(string mirror, string revision, CancellationToken cancellationToken)
        {
            lock (_remotes)
            {
                if (!_mirrors.TryGetValue(mirror, out var commits) || commits.Count == 0)
                {
                    return Task.FromResult<string?>(null);
                }

                string? found = revision is "refs/heads/main" or "main" ? commits[^1].Hash
                    : commits.Select(c => c.Hash).FirstOrDefault(h => revision.Length >= 7 && h.StartsWith(revision, StringComparison.Ordinal));
                return Task.FromResult(found);
            }
        }

        public Task<IReadOnlyList<AgentRepositoryEntry>> TreeAsync(string mirror, string commit, string folder, CancellationToken cancellationToken)
        {
            Dictionary<string, string> files = Files(mirror, commit);
            string prefix = folder.Length > 0 ? folder + "/" : "";
            List<AgentRepositoryEntry> entries = [];
            HashSet<string> folders = [];
            foreach ((string path, string text) in files.Where(f => f.Key.StartsWith(prefix, StringComparison.Ordinal)))
            {
                entries.Add(new AgentRepositoryEntry(path, true, Hash(text), Encoding.UTF8.GetByteCount(text)));
                string[] parts = path.Split('/');
                for (int i = 1; i < parts.Length; i++)
                {
                    folders.Add(string.Join('/', parts[..i]));
                }
            }

            foreach (string dir in folders.Where(d => d.StartsWith(prefix, StringComparison.Ordinal) && d.Length > prefix.Length))
            {
                entries.Add(new AgentRepositoryEntry(dir, false, TreeHash(files, dir), 0));
            }

            return Task.FromResult<IReadOnlyList<AgentRepositoryEntry>>(entries);
        }

        public Task<IReadOnlyList<AgentRepositoryCommit>> LogAsync(string mirror, string commit, string folder, int max, CancellationToken cancellationToken)
        {
            List<(string Hash, Dictionary<string, string> Files)> commits;
            lock (_remotes)
            {
                commits = _mirrors[mirror];
            }

            int at = commits.FindIndex(c => c.Hash == commit);
            List<AgentRepositoryCommit> log = [];
            for (int i = at; i >= 0 && log.Count < max; i--)
            {
                string tree = TreeHash(commits[i].Files, folder);
                if (i == 0 || TreeHash(commits[i - 1].Files, folder) != tree)
                {
                    log.Add(new AgentRepositoryCommit(commits[i].Hash, "Ada", DateTimeOffset.UnixEpoch.AddDays(i), $"Change {i}"));
                }
            }

            return Task.FromResult<IReadOnlyList<AgentRepositoryCommit>>(log);
        }

        public Task<byte[]> ReadAsync(string mirror, string hash, long max, CancellationToken cancellationToken)
        {
            lock (_remotes)
            {
                return Task.FromResult(Encoding.UTF8.GetBytes(_blobs[hash]));
            }
        }

        public Task DeleteAsync(string mirror, CancellationToken cancellationToken)
        {
            lock (_remotes)
            {
                _mirrors.Remove(mirror);
            }

            return Task.CompletedTask;
        }

        private Dictionary<string, string> Files(string mirror, string commit)
        {
            lock (_remotes)
            {
                return _mirrors[mirror].First(c => c.Hash == commit).Files;
            }
        }

        private static string TreeHash(Dictionary<string, string> files, string folder) =>
            Hash(string.Join('|', files.Where(f => folder.Length == 0 || f.Key.StartsWith(folder + "/", StringComparison.Ordinal)).OrderBy(f => f.Key, StringComparer.Ordinal)
                .Select(f => f.Key + "=" + Hash(f.Value))));

        private static string Hash(string text) => Convert.ToHexStringLower(SHA1.HashData(Encoding.UTF8.GetBytes(text)));
    }
}
