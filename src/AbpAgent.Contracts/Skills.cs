using System.Text.Json;

namespace AbpAgent;

/// <summary>A file or folder in a repository at a commit: its path from the repository's root, its object's hash and, for a file, its size.</summary>
public sealed record AgentRepositoryEntry(string Path, bool IsFile, string Hash, long Size);

/// <summary>A commit in a folder's history.</summary>
public sealed record AgentRepositoryCommit(string Hash, string Author, DateTimeOffset At, string Subject);

/// <summary>A connection a repository may sign in with: the scope it belongs to (none for the site's) and its name.</summary>
public sealed record AgentRepositoryConnection(Guid Id, Guid? ScopeId, string Name);

/// <summary>A repository that couldn't be reached or read, or an address the host won't fetch; the message says why, in words.</summary>
public sealed class AgentRepositoryException(string message) : Exception(message);

/// <summary>
/// The host's git, for skills repositories (ADR 0002). AbpAgent never runs git or holds a credential: it names a mirror
/// per source and reads through this. A mirror is the host's copy of a repository on this server; each server keeps
/// its own and fetches it when it lacks what the site read.
/// </summary>
public interface IAgentSkillRepositories
{
    /// <summary>The address as the host keeps it; <see cref="AgentRepositoryException"/> when it won't fetch it (a scheme it refuses, a sign-in in the address).</summary>
    string CheckAddress(string? address);

    /// <summary>Whether two addresses name the same repository; the default compares them as written, ignoring case and a trailing <c>.git</c> or <c>/</c>.</summary>
    bool SameAddress(string a, string b) => string.Equals(Trimmed(a), Trimmed(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>The connection, when there is one by that id; null otherwise.</summary>
    Task<AgentRepositoryConnection?> ConnectionAsync(Guid connectionId, CancellationToken cancellationToken);

    /// <summary>Whether this server has the mirror.</summary>
    bool HasMirror(string mirror);

    /// <summary>Fetches the repository's branches and tags into the mirror (made on first use), signing in with the connection when there is one.</summary>
    Task FetchAsync(string mirror, string address, Guid? connectionId, CancellationToken cancellationToken);

    /// <summary>The commit a ref (<c>refs/heads/main</c>), a branch, a tag or a hash, short or whole, stands for in the mirror; null when it has none.</summary>
    Task<string?> ResolveAsync(string mirror, string revision, CancellationToken cancellationToken);

    /// <summary>Everything under a folder at a commit, its whole depth, files with their sizes and folders; the empty folder is the root.</summary>
    Task<IReadOnlyList<AgentRepositoryEntry>> TreeAsync(string mirror, string commit, string folder, CancellationToken cancellationToken);

    /// <summary>The commits that changed a folder, newest first, from a commit back.</summary>
    Task<IReadOnlyList<AgentRepositoryCommit>> LogAsync(string mirror, string commit, string folder, int max, CancellationToken cancellationToken);

    /// <summary>A file's bytes by its hash; <see cref="AgentRepositoryException"/> past <paramref name="max"/> bytes.</summary>
    Task<byte[]> ReadAsync(string mirror, string hash, long max, CancellationToken cancellationToken);

    /// <summary>Deletes the mirror, on every server.</summary>
    Task DeleteAsync(string mirror, CancellationToken cancellationToken);

    /// <summary>
    /// Holds a name for the whole site until disposed, so one sync of a source runs at a time across servers. The
    /// default holds it on this server only, which is enough for a single server.
    /// </summary>
    Task<IAsyncDisposable> HoldAsync(string name, CancellationToken cancellationToken) => AgentLocalHolds.HoldAsync(name, cancellationToken);

    private static string Trimmed(string address)
    {
        string trimmed = address.Trim().TrimEnd('/');
        return trimmed.EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? trimmed[..^4] : trimmed;
    }
}

/// <summary>Holds on this server, for a host with one: a name is held by one caller at a time.</summary>
public static class AgentLocalHolds
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> Gates = new(StringComparer.Ordinal);

    public static async Task<IAsyncDisposable> HoldAsync(string name, CancellationToken cancellationToken)
    {
        SemaphoreSlim gate = Gates.GetOrAdd(name, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        return new Held(gate);
    }

    private sealed class Held(SemaphoreSlim gate) : IAsyncDisposable
    {
        private int _released;

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                gate.Release();
            }

            return ValueTask.CompletedTask;
        }
    }
}

/// <summary>A skill folder the host ships: its key (the folder's name) and its files, by path inside the folder, as text.</summary>
public sealed record AgentSkillFolder(string Key, IReadOnlyDictionary<string, string> Files);

/// <summary>
/// The skills one part of the host ships (its code, a plugin): where they come from (<c>plugin:{id}</c>, shown beside
/// each), and the folders; or, when they couldn't be read, why.
/// </summary>
public sealed record AgentSkillBundle(string Origin, IReadOnlyList<AgentSkillFolder> Folders, string? Problem = null);

/// <summary>The host's own skills (ADR 0002): they come after the site's and a scope's repositories, by key. The default: none.</summary>
public interface IAgentSkillBundles
{
    Task<IReadOnlyList<AgentSkillBundle>> ListAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Who a tool runs for when no agent is behind it: a person, in a scope (none for the site), read-only, and what asked
/// (<c>skill:{key}</c>), for the host's records.
/// </summary>
public sealed record AgentToolCaller(Guid PersonId, Guid? ScopeId, string Via)
{
    /// <summary>The item the call is about, when there is one.</summary>
    public Guid? ItemId { get; init; }
}

/// <summary>The default of a host that runs no tools for skills.</summary>
public static class AgentToolDefaults
{
    public static readonly AgentToolResult NotForSkills = new("This site doesn't run tools for skills.", true);

    /// <summary>A JSON object schema with no properties: what a tool without one takes.</summary>
    public static JsonElement EmptySchema { get; } = JsonDocument.Parse("""{"type":"object","properties":{}}""").RootElement.Clone();
}
