using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Volo.Abp;
using Volo.Abp.DependencyInjection;

namespace AbpAgent;

/// <summary>Skills' settings (<c>Agents:Skills</c>).</summary>
public class AgentSkillOptions
{
    public const string Section = "Agents:Skills";

    /// <summary>How often every repository is synced; at least a minute.</summary>
    public TimeSpan SyncEvery { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>How many skills one repository's folder may hold; the rest aren't read.</summary>
    public int MaxSkills { get; set; } = 200;

    /// <summary>Whether agents are offered the skills in effect where they run, as tools (<c>skill__{key}</c>).</summary>
    public bool OfferToAgents { get; set; } = true;
}

/// <summary>Where a scope's skills come from: a repository's address, the connection that signs in (none for a public one), a branch and a folder.</summary>
public sealed record AgentSkillSourceInput(string? Address, Guid? ConnectionId, string? Branch, string? Folder);

/// <summary>A scope's skills repository, and how its last sync went.</summary>
public sealed record AgentSkillSourceDto(string Address, Guid? ConnectionId, string? Connection, string Branch, string Folder, string? Commit, DateTime? SyncedAt,
    DateTime? TriedAt, string? Error);

/// <summary>A commit in a skill's history.</summary>
public sealed record AgentSkillCommitDto(string Hash, string Author, DateTimeOffset At, string Subject);

/// <summary>
/// Skills repositories (ADR 0002): a scope's source set or removed (audited as <see cref="AgentAuditTypes.SkillsSource"/>),
/// and each source synced: its mirror fetched, its branch's commit read, and every skill folder under its folder parsed
/// and checked. A skill that changed is read again; one a newer commit broke keeps its last good version with the problem
/// beside it; one gone from the branch is gone. A fetch that fails changes nothing but the source's error.
/// </summary>
public sealed class AgentSkillSources(AgentsDb agentsDb, IServiceProvider services, IAgentAudit audit, IOptions<AgentSkillOptions> options,
    ILogger<AgentSkillSources> logger) : ITransientDependency
{
    /// <summary>The site has no git for skills: the host gave no <see cref="IAgentSkillRepositories"/>.</summary>
    public const string NoRepositories = "This site doesn't read skills from repositories.";

    private IAgentSkillRepositories? Repositories => services.GetService<IAgentSkillRepositories>();

    private IAgentSkillRepositories Git => Repositories ?? throw new UserFriendlyException(NoRepositories);

    /// <summary>
    /// The tools a skill in a scope may name, by whether they only read: the host's tools for skills there, switched on.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, bool>> ToolNamesAsync(Guid? scopeId, CancellationToken cancellationToken)
    {
        Dictionary<string, bool> names = new(StringComparer.Ordinal);
        foreach (AgentTool tool in await services.GetRequiredService<IAgentTools>().ListForSkillsAsync(scopeId, cancellationToken))
        {
            names[tool.Name] = tool.ReadsOnly;
        }

        return names;
    }

    public async Task<AgentSkillSourceDto?> SourceAsync(Guid? scopeId, CancellationToken cancellationToken)
    {
        AgentSkillSource? source = await agentsDb.RunAsync(db => db.SkillSources.AsNoTracking().FirstOrDefaultAsync(s => s.ScopeId == scopeId, cancellationToken),
            cancellationToken: cancellationToken);
        if (source is null)
        {
            return null;
        }

        string? connection = source.ConnectionId is { } id && Repositories is { } git ? (await git.ConnectionAsync(id, cancellationToken))?.Name : null;
        return new AgentSkillSourceDto(source.Address, source.ConnectionId, connection, source.Branch, source.Folder, source.Commit, source.SyncedAt, source.TriedAt,
            source.Error);
    }

    /// <summary>Sets the scope's repository (only the scope's own connection for a scope's, the site's for the site's), then syncs it at once.</summary>
    public async Task<AgentSkillSourceDto> SetAsync(Guid? scopeId, AgentSkillSourceInput input, CancellationToken cancellationToken)
    {
        IAgentSkillRepositories git = Git;
        string address;
        try
        {
            address = git.CheckAddress(input.Address);
        }
        catch (AgentRepositoryException ex)
        {
            throw new UserFriendlyException(ex.Message);
        }

        string branch = input.Branch?.Trim() is { Length: > 0 } b ? b : "main";
        string folder = (input.Folder ?? "skills").Trim().Trim('/');
        if (!AgentRepositoryNames.IsRefName(branch))
        {
            throw new UserFriendlyException($"\"{branch}\" isn't a branch name skills can be read from.");
        }

        if (!AgentRepositoryNames.IsFolder(folder))
        {
            throw new UserFriendlyException($"\"{folder}\" isn't a folder in a repository: a relative path, or nothing for the root.");
        }

        if (input.ConnectionId is { } connectionId && (await git.ConnectionAsync(connectionId, cancellationToken) is not { } connection || connection.ScopeId != scopeId))
        {
            throw new UserFriendlyException(scopeId is null ? "There's no such site connection." : "There's no such connection here.");
        }

        (Guid id, string? goneMirror) = await agentsDb.RunAsync(async db =>
        {
            AgentSkillSource? source = await db.SkillSources.FirstOrDefaultAsync(s => s.ScopeId == scopeId, cancellationToken);
            string? gone = null;
            if (source is null)
            {
                source = new AgentSkillSource(Guid.NewGuid(), scopeId);
                await db.SkillSources.AddAsync(source, cancellationToken);
            }
            else if (!git.SameAddress(source.Address, address))
            {
                // Another repository: its mirror (on every server) and what it read go, and it's read from scratch.
                gone = source.Mirror;
                await db.Skills.Where(s => s.SourceId == source.Id).ExecuteDeleteAsync(cancellationToken);
            }

            (source.Address, source.ConnectionId, source.Branch, source.Folder, source.Commit) = (address, input.ConnectionId, branch, folder, null);
            return (source.Id, gone);
        }, requiresNew: true, cancellationToken);
        if (goneMirror is not null)
        {
            await git.DeleteAsync(goneMirror, cancellationToken);
        }

        await audit.WriteAsync(AgentAuditTypes.SkillsSource, "Scope", scopeId, scopeId?.ToString() ?? "site",
            new { source = new { address, branch, folder, connectionId = input.ConnectionId } }, cancellationToken);
        await SyncAsync(id, force: true, cancellationToken);
        return (await SourceAsync(scopeId, cancellationToken))!;
    }

    /// <summary>Removes the scope's repository: its skills go with it, and the site's (or the host's) show again.</summary>
    public async Task RemoveAsync(Guid? scopeId, CancellationToken cancellationToken)
    {
        AgentSkillSource? removed = await agentsDb.RunAsync(async db =>
        {
            if (await db.SkillSources.FirstOrDefaultAsync(s => s.ScopeId == scopeId, cancellationToken) is not { } source)
            {
                return null;
            }

            await db.Skills.Where(s => s.SourceId == source.Id).ExecuteDeleteAsync(cancellationToken);
            db.SkillSources.Remove(source);
            return source;
        }, requiresNew: true, cancellationToken);
        if (removed is null)
        {
            return;
        }

        if (Repositories is { } git)
        {
            await git.DeleteAsync(removed.Mirror, cancellationToken);
        }

        await audit.WriteAsync(AgentAuditTypes.SkillsSource, "Scope", scopeId, scopeId?.ToString() ?? "site", new { removed = removed.Address }, cancellationToken);
    }

    /// <summary>Syncs the scope's repository now ("sync now"); nothing when it has none.</summary>
    public async Task SyncScopeAsync(Guid? scopeId, CancellationToken cancellationToken)
    {
        Guid? id = await agentsDb.RunAsync(db => db.SkillSources.Where(s => s.ScopeId == scopeId).Select(s => (Guid?)s.Id).FirstOrDefaultAsync(cancellationToken),
            cancellationToken: cancellationToken);
        if (id is { } source)
        {
            await SyncAsync(source, force: false, cancellationToken);
        }
    }

    /// <summary>Syncs the sources whose repository is one of these addresses: the host heard that it changed (a push).</summary>
    public async Task SyncMatchingAsync(IReadOnlyCollection<string> addresses, CancellationToken cancellationToken)
    {
        if (Repositories is not { } git)
        {
            return;
        }

        var sources = await agentsDb.RunAsync(db => db.SkillSources.AsNoTracking().Select(s => new { s.Id, s.Address }).ToListAsync(cancellationToken),
            cancellationToken: cancellationToken);
        foreach (var source in sources.Where(s => addresses.Any(a => a.Length > 0 && git.SameAddress(a, s.Address))))
        {
            await SyncAsync(source.Id, force: false, cancellationToken);
        }
    }

    /// <summary>Syncs every source (the worker, every few minutes).</summary>
    public async Task SyncAllAsync(CancellationToken cancellationToken)
    {
        if (Repositories is null)
        {
            return;
        }

        List<Guid> ids = await agentsDb.RunAsync(db => db.SkillSources.Select(s => s.Id).ToListAsync(cancellationToken), cancellationToken: cancellationToken);
        foreach (Guid id in ids)
        {
            await SyncAsync(id, force: false, cancellationToken);
        }
    }

    /// <summary>
    /// Fetches the source and reads its branch's commit, unless that's the commit it was last read at (and it isn't
    /// <paramref name="force"/>d). One sync of a source at a time on the whole site: each server fetches its own mirror
    /// under the source's hold, so a sync never reads an older commit than the one before it, and the servers after the
    /// first find the commit read already.
    /// </summary>
    public async Task SyncAsync(Guid sourceId, bool force, CancellationToken cancellationToken)
    {
        IAgentSkillRepositories git = Git;
        await using IAsyncDisposable held = await git.HoldAsync($"skills:{sourceId:N}", cancellationToken);
        await agentsDb.RunAsync(async db =>
        {
            if (await db.SkillSources.FirstOrDefaultAsync(s => s.Id == sourceId, cancellationToken) is not { } source)
            {
                return;
            }

            source.TriedAt = DateTime.UtcNow;
            try
            {
                await git.FetchAsync(source.Mirror, source.Address, source.ConnectionId, cancellationToken);
                string head = await git.ResolveAsync(source.Mirror, $"refs/heads/{source.Branch}", cancellationToken)
                    ?? throw new AgentRepositoryException($"The repository has no branch \"{source.Branch}\".");
                string? note = null;
                if (force || head != source.Commit)
                {
                    note = await ReadAsync(db, git, source, head, cancellationToken);
                    (source.Commit, source.SyncedAt) = (head, DateTime.UtcNow);
                }

                source.Error = note;
            }
            catch (AgentRepositoryException ex) when (!cancellationToken.IsCancellationRequested)
            {
                source.Error = ex.Message.Length > 1000 ? ex.Message[..1000] : ex.Message;
                logger.LogWarning("Skills from {Address} couldn't be synced: {Error}", source.Address, source.Error);
            }
        }, requiresNew: true, cancellationToken);
    }

    /// <summary>A skill's history in a scope: the commits that changed its folder in the source it comes from there.</summary>
    public async Task<List<AgentSkillCommitDto>> HistoryAsync(Guid? scopeId, string key, CancellationToken cancellationToken)
    {
        if (Repositories is not { } git)
        {
            return [];
        }

        AgentSkillSource? found = await agentsDb.RunAsync(db => (from s in db.Skills.AsNoTracking()
                                                                  join src in db.SkillSources.AsNoTracking() on s.SourceId equals src.Id
                                                                  where s.Key == key && (src.ScopeId == null || src.ScopeId == scopeId)
                                                                  orderby src.ScopeId == null
                                                                  select src).FirstOrDefaultAsync(cancellationToken), cancellationToken: cancellationToken);
        if (found?.Commit is not { } commit)
        {
            return [];
        }

        string folder = found.Folder.Length > 0 ? $"{found.Folder}/{key}" : key;
        await EnsureMirrorAsync(git, found, commit, cancellationToken);
        return [.. (await git.LogAsync(found.Mirror, commit, folder, 50, cancellationToken)).Select(c => new AgentSkillCommitDto(c.Hash, c.Author, c.At, c.Subject))];
    }

    /// <summary>
    /// A skill as it is at a commit, tag or branch (a short hash too) of the repository it comes from in this scope: the
    /// scope's (when <paramref name="scopeAllowed"/>), then the site's; null when neither has it there. A branch can hold a
    /// skill that isn't live yet, so a pull request's can be tested before it's merged.
    /// </summary>
    public async Task<(AgentParsedSkill Skill, string Origin, string Commit)?> AtAsync(Guid? scopeId, string key, string revision, bool scopeAllowed,
        CancellationToken cancellationToken)
    {
        if (Repositories is not { } git || !AgentSkillFolders.IsKey(key) || !AgentRepositoryNames.IsRefName(revision))
        {
            return null;
        }

        List<AgentSkillSource> candidates = await agentsDb.RunAsync(db => db.SkillSources.AsNoTracking()
            .Where(s => s.ScopeId == null || scopeAllowed && s.ScopeId == scopeId).ToListAsync(cancellationToken), cancellationToken: cancellationToken);
        foreach (AgentSkillSource source in candidates.OrderBy(s => s.ScopeId is null))
        {
            await EnsureMirrorAsync(git, source, source.Commit, cancellationToken);
            string? commit = await git.ResolveAsync(source.Mirror, $"refs/heads/{revision}", cancellationToken)
                ?? await git.ResolveAsync(source.Mirror, $"refs/tags/{revision}", cancellationToken)
                ?? await git.ResolveAsync(source.Mirror, revision, cancellationToken);
            if (commit is null)
            {
                continue;
            }

            string folder = source.Folder.Length > 0 ? $"{source.Folder}/{key}" : key;
            List<(string Path, AgentRepositoryEntry Entry)> files = [.. (await git.TreeAsync(source.Mirror, commit, folder, cancellationToken))
                .Where(e => e.IsFile && e.Path.StartsWith(folder + "/", StringComparison.Ordinal)).Select(e => (e.Path[(folder.Length + 1)..], e))];
            if (!files.Any(f => f.Path == "SKILL.md"))
            {
                continue;
            }

            IReadOnlyDictionary<string, bool> tools = await ToolNamesAsync(source.ScopeId, cancellationToken);
            AgentParsedSkill parsed = AgentSkillFolders.Parse(key, await FilesAsync(git, source, files, cancellationToken),
                name => tools.TryGetValue(name, out bool reads) ? reads : null);
            string changed = await git.LogAsync(source.Mirror, commit, folder, 1, cancellationToken) is [var last, ..] ? last.Hash : commit;
            return (parsed, source.ScopeId is null ? AgentSkillOrigins.Site : AgentSkillOrigins.Scope, changed);
        }

        return null;
    }

    /// <summary>
    /// Fetches this server's mirror of a source when it hasn't got one, or lacks the commit the site read (another server
    /// synced it). A fetch that fails leaves the read to say what's missing.
    /// </summary>
    private async Task EnsureMirrorAsync(IAgentSkillRepositories git, AgentSkillSource source, string? commit, CancellationToken cancellationToken)
    {
        if (git.HasMirror(source.Mirror) && (commit is null || await git.ResolveAsync(source.Mirror, commit, cancellationToken) is not null))
        {
            return;
        }

        try
        {
            await git.FetchAsync(source.Mirror, source.Address, source.ConnectionId, cancellationToken);
        }
        catch (AgentRepositoryException ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Skills from {Address} couldn't be fetched to this server: {Error}", source.Address, ex.Message);
        }
    }

    /// <summary>Reads every skill folder under the source's folder at a commit; says so when there were more than it reads.</summary>
    private async Task<string?> ReadAsync(IAgentsDbContext db, IAgentSkillRepositories git, AgentSkillSource source, string head, CancellationToken cancellationToken)
    {
        int max = Math.Max(1, options.Value.MaxSkills);
        string prefix = source.Folder.Length > 0 ? source.Folder + "/" : "";
        IReadOnlyList<AgentRepositoryEntry> entries = await git.TreeAsync(source.Mirror, head, source.Folder, cancellationToken);
        var folders = entries.Where(e => e.Path.StartsWith(prefix, StringComparison.Ordinal) && e.Path.Length > prefix.Length)
            .Select(e => (Rel: e.Path[prefix.Length..], Entry: e))
            .GroupBy(x => x.Rel.Split('/')[0], StringComparer.Ordinal)
            .Where(g => g.Any(x => x.Entry.IsFile && x.Rel == $"{g.Key}/SKILL.md"))
            .OrderBy(g => g.Key, StringComparer.Ordinal).Take(max).ToList();
        IReadOnlyDictionary<string, bool> tools = await ToolNamesAsync(source.ScopeId, cancellationToken);
        Dictionary<string, AgentSkill> stored = await db.Skills.Where(s => s.SourceId == source.Id).ToDictionaryAsync(s => s.Key, cancellationToken);
        foreach (var folder in folders)
        {
            string key = folder.Key;
            string? tree = folder.FirstOrDefault(x => !x.Entry.IsFile && x.Rel == key).Entry?.Hash;
            AgentSkill? skill = stored.GetValueOrDefault(key);
            if (skill is { Valid: true, Problem: null } && skill.Tree == tree)
            {
                continue;
            }

            if (skill is null)
            {
                skill = new AgentSkill(Guid.NewGuid(), source.Id, source.ScopeId, key) { Name = key };
                await db.Skills.AddAsync(skill, cancellationToken);
            }

            try
            {
                Dictionary<string, string> files = await FilesAsync(git, source, folder.Where(x => x.Entry.IsFile).Select(x => (x.Rel[(key.Length + 1)..], x.Entry)),
                    cancellationToken);
                AgentParsedSkill parsed = AgentSkillFolders.Parse(key, files, name => tools.TryGetValue(name, out bool reads) ? reads : null);
                string commit = await git.LogAsync(source.Mirror, head, prefix + key, 1, cancellationToken) is [var last, ..] ? last.Hash : head;
                Store(skill, parsed, commit, tree);
            }
            catch (AgentSkillProblem problem)
            {
                (skill.Problem, skill.ProblemCommit, skill.UpdatedAt) = (problem.Message, head, DateTime.UtcNow);
            }
        }

        HashSet<string> present = [.. folders.Select(f => f.Key)];
        db.Skills.RemoveRange(stored.Values.Where(s => !present.Contains(s.Key)));
        return folders.Count == max && entries.Count(e => !e.IsFile && e.Path.Length > prefix.Length && !e.Path[prefix.Length..].Contains('/')) > max
            ? $"Only the first {max} skills are read."
            : null;
    }

    /// <summary>The files a skill uses (SKILL.md, the schemas, examples, references), each and all within their limits.</summary>
    private static async Task<Dictionary<string, string>> FilesAsync(IAgentSkillRepositories git, AgentSkillSource source,
        IEnumerable<(string Path, AgentRepositoryEntry Entry)> files, CancellationToken cancellationToken)
    {
        Dictionary<string, string> read = new(StringComparer.Ordinal);
        long total = 0;
        foreach ((string path, AgentRepositoryEntry entry) in files)
        {
            if (!AgentSkillFolders.IsUsed(path))
            {
                continue;
            }

            long max = path == "SKILL.md" ? AgentSkillFolders.MaxSkillMd : AgentSkillFolders.MaxFile;
            if (entry.Size > max)
            {
                throw new AgentSkillProblem($"{path} is larger than {max / 1024} KB.");
            }

            if ((total += entry.Size) > AgentSkillFolders.MaxFolder)
            {
                throw new AgentSkillProblem($"Its files come to more than {AgentSkillFolders.MaxFolder / 1024 / 1024} MB.");
            }

            try
            {
                read[path] = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(await git.ReadAsync(source.Mirror, entry.Hash, max, cancellationToken));
            }
            catch (DecoderFallbackException)
            {
                throw new AgentSkillProblem($"{path} isn't UTF-8 text.");
            }
        }

        return read;
    }

    private static void Store(AgentSkill skill, AgentParsedSkill parsed, string commit, string? tree)
    {
        skill.Valid = true;
        (skill.Commit, skill.Tree, skill.Problem, skill.ProblemCommit, skill.UpdatedAt) = (commit, tree, null, null, DateTime.UtcNow);
        (skill.Name, skill.Description, skill.Emoji, skill.Instructions, skill.Model, skill.Tools) =
            (Cut(parsed.Name, 200), parsed.Description, parsed.Emoji is { Length: <= 16 } e ? e : null, parsed.Instructions, parsed.Model, parsed.Tools);
        skill.Localized = JsonSerializer.Serialize(parsed.Localized);
        skill.InputSchema = parsed.InputSchema?.ToJsonString();
        skill.OutputSchema = parsed.OutputSchema?.ToJsonString();
        skill.Examples = JsonSerializer.Serialize(parsed.Examples);
        skill.References = JsonSerializer.Serialize(parsed.References);
    }

    private static string Cut(string text, int max) => text.Length > max ? text[..max] : text;
}

/// <summary>
/// Keeps every skills repository in step (ADR 0002): each a minute after start, then every
/// <see cref="AgentSkillOptions.SyncEvery"/>. It runs on every server, each keeping its own mirror fresh; the skills are
/// written once.
/// </summary>
public sealed class AgentSkillSyncWorker(IServiceScopeFactory scopes, IOptions<AgentSkillOptions> options, ILogger<AgentSkillSyncWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        TimeSpan every = options.Value.SyncEvery < TimeSpan.FromMinutes(1) ? TimeSpan.FromMinutes(1) : options.Value.SyncEvery;
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await using AsyncServiceScope scope = scopes.CreateAsyncScope();
                    if (scope.ServiceProvider.GetService<IAgentSkillRepositories>() is not null)
                    {
                        await scope.ServiceProvider.GetRequiredService<AgentSkillSources>().SyncAllAsync(stoppingToken);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "Syncing the skills repositories failed; it runs again shortly.");
                }

                await Task.Delay(every, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}

/// <summary>Where a skill in effect comes from, as lists show it; a host's own are <c>plugin:{id}</c> or what its bundles say.</summary>
public static class AgentSkillOrigins
{
    public const string Scope = "scope";
    public const string Site = "site";

    /// <summary>A scope's own, while the site doesn't let it have its own: shown, never in effect.</summary>
    public const string ScopeIgnored = "scope-ignored";
}
