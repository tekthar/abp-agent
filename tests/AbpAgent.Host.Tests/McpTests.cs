using System.ComponentModel;
using System.Data.Common;
using System.Net.Http.Json;
using System.Text.Json;
using AbpAgent.Mcp;
using AbpAgent.SampleHost;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ModelContextProtocol.Server;
using Npgsql;
using Volo.Abp.EntityFrameworkCore;

namespace AbpAgent.Host.Tests;

/// <summary>
/// Outside MCP servers' tools (ADR 0003) on the sample help desk, against a real MCP server in the test (the SDK abp-mcp
/// 0.7.0 is on), whose tools carry MCP 2026-07-28's titles and hints: a site server everyone shares a key on and a desk's
/// server each person signs in to. Tools found and allowed by what the server says, a skill and an agent calling them with
/// the right sign-in, and the calls kept. Needs Postgres, as <see cref="AgentsAloneTests"/> does.
/// </summary>
[Collection(HostCollection.Name)]
public sealed class McpTests : IAsyncLifetime
{
    private static readonly string Server =
        Environment.GetEnvironmentVariable("ABPAGENT_TEST_POSTGRES") is { Length: > 0 } server ? server : "Host=localhost;Port=5432;Username=postgres;Password=postgres";

    private const string Admin = "00000000-0000-0000-0000-0000000000a1";
    private const string Ben = "00000000-0000-0000-0000-0000000000b1";

    private readonly string _database = "agents_mcp_" + Guid.NewGuid().ToString("N")[..12];
    private readonly Servers _servers = new();
    private readonly ReadOnlyActs _acts = new();
    private WebApplication? _outside;
    private WebApplicationFactory<Program>? _factory;

    public async Task InitializeAsync()
    {
        lock (DocsTools.Seen)
        {
            DocsTools.Seen.Clear(); // each test's own sign-ins
        }

        // The outside server: Streamable HTTP, stateless, tools that say what they do (and one that says nothing).
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddMcpServer().WithHttpTransport(o => o.Stateless = true).WithTools<DocsTools>();
        _outside = builder.Build();
        _outside.MapMcp("/mcp");
        await _outside.StartAsync();
        _servers.Address = new Uri(_outside.Urls.First() + "/mcp");

        Environment.SetEnvironmentVariable("ConnectionStrings__Default", $"{Server};Database={_database}");
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(host => host.ConfigureTestServices(services =>
        {
            services.Replace(ServiceDescriptor.Singleton<IAgentMcpServers>(_servers));
            services.AddSingleton<IAgentSkillBundles>(new LookupSkill());
            // A host whose stores refuse writes in an act that may only read.
            services.Replace(ServiceDescriptor.Singleton<IAgentActingScope>(_acts));
            services.Configure<AbpDbContextOptions>(o => o.PreConfigure(c => c.DbContextOptions.AddInterceptors(_acts)));
        }));
    }

    public async Task DisposeAsync()
    {
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }

        if (_outside is not null)
        {
            await _outside.DisposeAsync();
        }

        NpgsqlConnection.ClearAllPools();
        await using NpgsqlConnection connection = new($"{Server};Database=postgres");
        await connection.OpenAsync();
        await using NpgsqlCommand drop = new($"DROP DATABASE IF EXISTS \"{_database}\" WITH (FORCE)", connection);
        await drop.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task A_servers_tools_are_found_by_what_it_says_and_a_skill_calls_an_allowed_read_with_its_key()
    {
        JsonElement listed = await SendAsync(HttpMethod.Get, "/api/agent/mcp-servers", Admin);
        Assert.Equal(["Docs"], listed.EnumerateArray().Select(s => s.GetProperty("name").GetString()));

        JsonElement docs = await SendAsync(HttpMethod.Post, $"/api/agent/mcp-servers/{Servers.Docs}/discover", Admin);
        JsonElement search = Tool(docs, "search_docs");
        Assert.Equal(("mcp__docs__search_docs", "Search the docs", true, false, false),
            (search.GetProperty("fullName").GetString(), search.GetProperty("title").GetString(), search.GetProperty("readOnly").GetBoolean(),
                search.GetProperty("destructive").GetBoolean(), search.GetProperty("allowed").GetBoolean()));
        JsonElement delete = Tool(docs, "delete_page");
        Assert.Equal((false, true), (delete.GetProperty("readOnly").GetBoolean(), delete.GetProperty("destructive").GetBoolean()));
        // A tool that says nothing isn't a read.
        Assert.False(Tool(docs, "post_note").GetProperty("readOnly").GetBoolean());

        HttpResponseMessage refused = await RawAsync(HttpMethod.Put, $"/api/agent/mcp-servers/tools/{delete.GetProperty("id").GetString()}", Admin, new { allowed = true });
        Assert.False(refused.IsSuccessStatusCode);
        Assert.Contains("isn't marked read-only", await refused.Content.ReadAsStringAsync());
        Assert.True((await SendAsync(HttpMethod.Put, $"/api/agent/mcp-servers/tools/{search.GetProperty("id").GetString()}", Admin, new { allowed = true }))
            .GetProperty("allowed").GetBoolean());

        // The host's skill names the allowed tool; it runs as Ada, with the server's shared key.
        JsonElement result = await SendAsync(HttpMethod.Post, "/api/agent/skills/lookup/try", Admin, new { input = "refunds" });
        Assert.Equal(1, result.GetProperty("toolCalls").GetInt32());

        JsonElement calls = await SendAsync(HttpMethod.Get, $"/api/agent/mcp-servers/{Servers.Docs}/calls", Admin);
        JsonElement call = Assert.Single(calls.EnumerateArray());
        Assert.Equal(("skill:lookup", "ok", "mcp__docs__search_docs", "Ada (admin)"),
            (call.GetProperty("caller").GetString(), call.GetProperty("outcome").GetString(), call.GetProperty("tool").GetString(),
                call.GetProperty("accountName").GetString()));
        Assert.Equal(["Bearer site-key"], _servers.Seen);

        // Only a site admin manages the site's servers.
        Assert.Equal(System.Net.HttpStatusCode.Forbidden, (await RawAsync(HttpMethod.Get, "/api/agent/mcp-servers", Ben)).StatusCode);
    }

    [Fact]
    public async Task An_agent_given_a_server_each_person_signs_in_to_reads_with_its_starters_own_sign_in()
    {
        // The desk's server, found and its read allowed by the desk's admin.
        JsonElement desk = await SendAsync(HttpMethod.Post, $"/api/agent/scopes/DESK/mcp-servers/{Servers.Desk}/discover", Admin);
        await SendAsync(HttpMethod.Put, $"/api/agent/scopes/DESK/mcp-servers/tools/{Tool(desk, "who_am_i").GetProperty("id").GetString()}", Admin, new { allowed = true });
        await SendAsync(HttpMethod.Post, $"/api/agent/mcp-servers/{Servers.Docs}/discover", Admin);

        await SendAsync(HttpMethod.Put, "/api/agents/settings", Admin, new { enabled = true });
        string agent = (await SendAsync(HttpMethod.Post, "/api/agents", Admin, new
        {
            key = "reader", offerAll = true, instructions = "demo: mcp__desk__who_am_i {}\ndemo-answer: Read it.",
        })).GetProperty("id").GetString()!;
        await SendAsync(HttpMethod.Put, $"/api/desks/DESK/agents/{agent}/take", Admin, new { roleKey = "helper" });

        // A site agent may have only the site's servers; the site's shared one only from who manages it.
        HttpResponseMessage notHere = await RawAsync(HttpMethod.Put, $"/api/agent/agents/{agent}/mcp-servers", Admin, new { serverIds = new[] { Servers.Desk } });
        Assert.False(notHere.IsSuccessStatusCode);
        JsonElement choices = await SendAsync(HttpMethod.Put, $"/api/agent/agents/{agent}/mcp-servers", Admin, new { serverIds = new[] { Servers.Docs } });
        Assert.True(choices.EnumerateArray().Single(c => c.GetProperty("name").GetString() == "Docs").GetProperty("given").GetBoolean());

        // The shared server's read asks by the agent's settings and is never "Always"; its destructive tool is off until turned on.
        JsonElement tools = await SendAsync(HttpMethod.Get, $"/api/agent/agents/{agent}/tools", Admin);
        JsonElement read = tools.EnumerateArray().Single(t => t.GetProperty("name").GetString() == "mcp__docs__search_docs");
        Assert.Equal((false, true), (read.GetProperty("readsOnly").GetBoolean(), read.GetProperty("fromPlugin").GetBoolean()));
        JsonElement destroy = tools.EnumerateArray().Single(t => t.GetProperty("name").GetString() == "mcp__docs__delete_page");
        Assert.Equal((true, true), (destroy.GetProperty("optIn").GetBoolean(), destroy.GetProperty("alwaysAsks").GetBoolean()));

        // A desk's own agent may have the desk's server each person signs in to; its run reads with Ben's own sign-in.
        string own = (await SendAsync(HttpMethod.Post, "/api/desks/DESK/agents", Admin, new
        {
            key = "desk-reader", instructions = "demo: mcp__desk__who_am_i {}\ndemo-answer: Read it.", roleKey = "helper",
        })).GetProperty("id").GetString()!;
        await SendAsync(HttpMethod.Put, $"/api/agent/agents/{own}/mcp-servers", Admin, new { serverIds = new[] { Servers.Desk } });
        string ticket = (await SendAsync(HttpMethod.Post, "/api/tickets", Ben, new { desk = "DESK", title = "Who am I", body = "Details" })).GetProperty("key").GetString()!;
        JsonElement run = await FinishedAsync(await SendAsync(HttpMethod.Post, $"/api/tickets/{ticket}/agent-runs", Ben, new { agentId = own, prompt = "Read it" }));
        Assert.Equal("done", run.GetProperty("state").GetString());
        Assert.Contains(run.GetProperty("steps").EnumerateArray(), s => s.GetProperty("name").GetString() == "mcp__desk__who_am_i" && s.GetProperty("outcome").GetString() == "done");
        Assert.Contains($"Bearer person-{Ben}", _servers.Seen);

        // The read ran in an act that may only read, and its log was kept all the same: the package's own record.
        Assert.True(_acts.ReadActs > 0);
        JsonElement call = Assert.Single((await SendAsync(HttpMethod.Get, $"/api/agent/scopes/DESK/mcp-servers/{Servers.Desk}/calls", Admin)).EnumerateArray());
        Assert.Equal(($"agent:{own}", Ben), (call.GetProperty("caller").GetString(), call.GetProperty("accountId").GetString()));
    }

    /// <summary>
    /// Acts as a host whose stores may only read in an act that may only read: a write there is refused, unless the
    /// package says it's keeping its own records (<see cref="IAgentActingScope.Keeping"/>).
    /// </summary>
    private sealed class ReadOnlyActs : DbCommandInterceptor, IAgentActingScope
    {
        private static readonly AsyncLocal<bool> ReadOnly = new();
        private int _readActs;

        public int ReadActs => _readActs;

        public IDisposable? Begin(AgentActing acting)
        {
            if (acting.ReadOnly)
            {
                Interlocked.Increment(ref _readActs);
            }

            return Set(ReadOnly.Value || acting.ReadOnly);
        }

        public IDisposable? Keeping() => Set(false);

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default) => ValueTask.FromResult(Check(command, result));

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default) => ValueTask.FromResult(Check(command, result));

        private static T Check<T>(DbCommand command, T result) =>
            ReadOnly.Value && command.CommandText.TrimStart().StartsWith("INSERT", StringComparison.OrdinalIgnoreCase)
                ? throw new InvalidOperationException("This act may only read.")
                : result;

        private static IDisposable Set(bool value)
        {
            bool before = ReadOnly.Value;
            ReadOnly.Value = value;
            return new Restore(before);
        }

        private sealed class Restore(bool before) : IDisposable
        {
            public void Dispose() => ReadOnly.Value = before;
        }
    }

    private static JsonElement Tool(JsonElement server, string name) => server.GetProperty("tools").EnumerateArray().Single(t => t.GetProperty("name").GetString() == name);

    private async Task<JsonElement> FinishedAsync(JsonElement run)
    {
        string id = run.GetProperty("id").GetString()!;
        for (int i = 0; i < 150; i++)
        {
            JsonElement now = await SendAsync(HttpMethod.Get, $"/api/agent-runs/{id}", Ben);
            if (now.GetProperty("state").GetString() is "done" or "failed" or "stopped" or "waiting")
            {
                return now;
            }

            await Task.Delay(200);
        }

        throw new TimeoutException($"The run {id} didn't finish.");
    }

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

    /// <summary>The host's servers: the site's Docs, everyone on one key, and the desk's, each person with their own sign-in.</summary>
    private sealed class Servers : IAgentMcpServers
    {
        public static readonly Guid Docs = Guid.Parse("00000000-0000-0000-0000-00000000d0c5");
        public static readonly Guid Desk = Guid.Parse("00000000-0000-0000-0000-00000000de5c");

        public Uri Address { get; set; } = new("http://127.0.0.1/mcp");

        /// <summary>The Authorization headers the outside server was sent, in order.</summary>
        public List<string> Seen => DocsTools.Seen;

        public Task<IReadOnlyList<AgentMcpServer>> ListAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<AgentMcpServer>>(
        [
            new AgentMcpServer(Docs, null, "Docs", "docs", "connected", EachPerson: false),
            new AgentMcpServer(Desk, SampleDirectory.DeskId("DESK"), "Desk notes", "desk", "connected", EachPerson: true),
        ]);

        public Task<AgentMcpEndpoint> EndpointAsync(Guid serverId, Guid? personId, CancellationToken cancellationToken) =>
            Task.FromResult(new AgentMcpEndpoint(Address, new Dictionary<string, string>
            {
                ["Authorization"] = serverId == Desk
                    ? $"Bearer person-{personId ?? throw new AgentMcpServerException("Sign in to Desk notes first.")}"
                    : "Bearer site-key",
            }));
    }

    /// <summary>A skill the host ships: it looks a word up in the docs, through the outside server.</summary>
    private sealed class LookupSkill : IAgentSkillBundles
    {
        public Task<IReadOnlyList<AgentSkillBundle>> ListAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<AgentSkillBundle>>(
        [
            new AgentSkillBundle("plugin:docs", [new AgentSkillFolder("lookup", new Dictionary<string, string>
            {
                ["SKILL.md"] = "---\nname: lookup\ndescription: Looks a word up in the docs.\nallowed-tools: [mcp__docs__search_docs]\n---\n\n"
                    + "Look it up.\ndemo: mcp__docs__search_docs {\"query\":\"refunds\"}\ndemo-answer: Found it.",
            })]),
        ]);
    }
}

/// <summary>The outside server's tools, as a server on the 2026-07-28 revision describes them: titles and behaviour hints.</summary>
[McpServerToolType]
public sealed class DocsTools
{
    public static List<string> Seen { get; } = [];

    [McpServerTool(Name = "search_docs", Title = "Search the docs", ReadOnly = true, Destructive = false, Idempotent = true), Description("Searches the docs.")]
    public static string SearchDocs(string query, IHttpContextAccessor http)
    {
        lock (Seen)
        {
            Seen.Add(http.HttpContext?.Request.Headers.Authorization.ToString() ?? "");
        }

        return $"Pages about {query}: Refunds, Returns.";
    }

    [McpServerTool(Name = "who_am_i", ReadOnly = true, Destructive = false), Description("Says whose sign-in asked.")]
    public static string WhoAmI(IHttpContextAccessor http)
    {
        string said = http.HttpContext?.Request.Headers.Authorization.ToString() ?? "";
        lock (Seen)
        {
            Seen.Add(said);
        }

        return $"You are {said}.";
    }

    [McpServerTool(Name = "delete_page", Destructive = true), Description("Deletes a page.")]
    public static string DeletePage(string page) => $"Deleted {page}.";

    [McpServerTool(Name = "post_note"), Description("Posts a note.")]
    public static string PostNote(string text) => $"Posted {text}.";
}
