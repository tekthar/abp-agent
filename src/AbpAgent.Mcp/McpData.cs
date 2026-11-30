using Microsoft.EntityFrameworkCore;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Entities;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Uow;

namespace AbpAgent.Mcp;

/// <summary>
/// A tool an outside server offers (ADR 0003): as the server last described it, and whether an admin of the server's
/// scope allowed it for skills. Only one the server marks read-only (and not destructive) can be allowed.
/// </summary>
public class AgentMcpTool : Entity<Guid>
{
    protected AgentMcpTool()
    {
    }

    public AgentMcpTool(Guid id, Guid serverId, Guid? scopeId, string name) : base(id)
    {
        ServerId = serverId;
        ScopeId = scopeId;
        Name = name;
    }

    public Guid ServerId { get; private set; }

    /// <summary>The server's scope; none for a site server's.</summary>
    public Guid? ScopeId { get; private set; }

    /// <summary>The server's own name for it.</summary>
    public string Name { get; private set; } = "";

    /// <summary>What a model calls it: <c>mcp__{prefix}__{name}</c>.</summary>
    public string FullName { get; set; } = "";

    public string? Title { get; set; }
    public string Description { get; set; } = "";

    /// <summary>Its input's JSON Schema, as the server gave it.</summary>
    public string InputSchema { get; set; } = "{}";

    /// <summary>The server says it only reads (its readOnlyHint, and no destructiveHint).</summary>
    public bool ReadOnly { get; set; }

    /// <summary>The server says it may destroy something (its destructiveHint).</summary>
    public bool Destructive { get; set; }

    public bool Allowed { get; set; }
    public DateTime SeenAt { get; set; }
}

/// <summary>A call to an outside tool: for whom, in which scope, what asked, how it went. Never its input or output.</summary>
public class AgentMcpToolCall : Entity<Guid>
{
    protected AgentMcpToolCall()
    {
    }

    public AgentMcpToolCall(Guid id) : base(id)
    {
    }

    public DateTime At { get; set; }
    public Guid AccountId { get; set; }
    public Guid? ScopeId { get; set; }
    public Guid ServerId { get; set; }
    public string Tool { get; set; } = "";

    /// <summary>What asked: <c>skill:{key}</c>, <c>agent:{id}</c>.</summary>
    public string Caller { get; set; } = "";

    /// <summary><c>ok</c>, <c>error</c> (the tool said so) or <c>failed</c> (the server couldn't be reached).</summary>
    public string Outcome { get; set; } = "failed";

    public string? Error { get; set; }
    public int DurationMs { get; set; }
}

/// <summary>A server an agent may use, who gave it and when.</summary>
public class AgentMcpServerGrant
{
    protected AgentMcpServerGrant()
    {
    }

    public AgentMcpServerGrant(Guid agentId, Guid serverId, Guid grantedBy)
    {
        AgentId = agentId;
        ServerId = serverId;
        GrantedBy = grantedBy;
        GrantedAt = DateTime.UtcNow;
    }

    public Guid AgentId { get; private set; }
    public Guid ServerId { get; private set; }
    public Guid GrantedBy { get; private set; }
    public DateTime GrantedAt { get; private set; }
}

/// <summary>AbpAgent.Mcp's tables, as the host has them in its own context, which replaces this one.</summary>
[ConnectionStringName("Default")]
public interface IAgentMcpDbContext : IEfCoreDbContext
{
    DbSet<AgentMcpTool> McpTools { get; }
    DbSet<AgentMcpToolCall> McpToolCalls { get; }
    DbSet<AgentMcpServerGrant> McpServerGrants { get; }
}

/// <summary>AbpAgent.Mcp's model: <c>builder.ConfigureAgentMcp()</c> in the host context's <c>OnModelCreating</c>.</summary>
public static class AgentMcpModel
{
    public static ModelBuilder ConfigureAgentMcp(this ModelBuilder builder)
    {
        builder.Entity<AgentMcpTool>(b =>
        {
            b.ToTable("mcp_tools", AgentsModel.Schema);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Name).HasMaxLength(128).IsRequired();
            b.Property(x => x.FullName).HasMaxLength(64).IsRequired();
            b.Property(x => x.Title).HasMaxLength(200);
            b.Property(x => x.Description).HasMaxLength(2000).IsRequired();
            b.Property(x => x.InputSchema).IsRequired();
            b.HasIndex(x => new { x.ServerId, x.Name }).IsUnique();
            b.HasIndex(x => new { x.ScopeId, x.FullName });
        });

        builder.Entity<AgentMcpToolCall>(b =>
        {
            b.ToTable("mcp_tool_calls", AgentsModel.Schema);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Tool).HasMaxLength(64).IsRequired();
            b.Property(x => x.Caller).HasMaxLength(200).IsRequired();
            b.Property(x => x.Outcome).HasMaxLength(16).IsRequired();
            b.Property(x => x.Error).HasMaxLength(1000);
            b.HasIndex(x => new { x.ServerId, x.At });
            b.HasIndex(x => x.AccountId);
            b.HasIndex(x => x.At);
        });

        builder.Entity<AgentMcpServerGrant>(b =>
        {
            b.ToTable("agent_mcp_servers", AgentsModel.Schema);
            b.HasKey(x => new { x.AgentId, x.ServerId });
            b.HasIndex(x => x.ServerId);
        });

        return builder;
    }
}

/// <summary>Runs AbpAgent.Mcp's work in a unit of work: the caller's when there is one, or a new one.</summary>
public class AgentMcpDb(IUnitOfWorkManager unitOfWorkManager, IDbContextProvider<IAgentMcpDbContext> provider) : ITransientDependency
{
    public async Task<T> RunAsync<T>(Func<IAgentMcpDbContext, Task<T>> work, CancellationToken cancellationToken = default, bool requiresNew = false)
    {
        using IUnitOfWork uow = unitOfWorkManager.Begin(requiresNew: requiresNew);
        IAgentMcpDbContext db = await provider.GetDbContextAsync();
        T result = await work(db);
        await uow.CompleteAsync(cancellationToken);
        return result;
    }

    public Task RunAsync(Func<IAgentMcpDbContext, Task> work, CancellationToken cancellationToken = default, bool requiresNew = false) =>
        RunAsync<bool>(async db => { await work(db); return true; }, cancellationToken, requiresNew);
}
