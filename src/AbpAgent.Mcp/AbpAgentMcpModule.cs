using AbpAgent.HttpApi;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Volo.Abp.AspNetCore.Mvc;
using Volo.Abp.Modularity;

namespace AbpAgent.Mcp;

/// <summary>
/// Outside MCP servers' tools for agents and skills (ADR 0003). The host lists this module in its DependsOn, maps the
/// tables in its own context (<see cref="AgentMcpModel.ConfigureAgentMcp"/>, the context implementing
/// <see cref="IAgentMcpDbContext"/> and replacing it), gives its servers (<see cref="IAgentMcpServers"/>), registers
/// <see cref="AgentToolsWithMcp"/> over its own IAgentTools, and adds its outbound guard to the HTTP client
/// <see cref="AgentMcpClient.HttpClientName"/>.
/// </summary>
[DependsOn(typeof(AbpAgentModule), typeof(AbpAgentHttpApiModule))]
public class AbpAgentMcpModule : AbpModule
{
    public override void PreConfigureServices(ServiceConfigurationContext context) =>
        PreConfigure<IMvcBuilder>(mvc => mvc.AddApplicationPartIfNotExists(typeof(AbpAgentMcpModule).Assembly));

    public override void ConfigureServices(ServiceConfigurationContext context)
    {
        context.Services.AddHttpClient(AgentMcpClient.HttpClientName);
        context.Services.TryAddTransient<IAgentMcpServers, NoMcpServers>();
    }
}

/// <summary>The default: no servers, until the host gives its own.</summary>
public sealed class NoMcpServers : IAgentMcpServers
{
    public Task<IReadOnlyList<AgentMcpServer>> ListAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<AgentMcpServer>>([]);

    public Task<AgentMcpEndpoint> EndpointAsync(Guid serverId, Guid? personId, CancellationToken cancellationToken) =>
        throw new AgentMcpServerException("This site has no MCP servers.");
}
