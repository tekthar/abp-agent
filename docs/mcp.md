# Outside MCP servers (AbpAgent.Mcp)

AbpAgent.Mcp lets agents and skills use the tools of outside servers that speak the Model Context Protocol: docs, designs,
tickets kept elsewhere. The servers stay your connections; AbpAgent.Mcp keeps what each offers, which tools admins let
skills use, which servers each agent was given, and a log of calls. The decision is [ADR 0003](adr/0003-outside-mcp-tools.md).

## Hosting it

```csharp
[DependsOn(typeof(AbpAgentMcpModule))]
public class MyModule : AbpModule
{
    public override void ConfigureServices(ServiceConfigurationContext context)
    {
        context.Services.Replace(ServiceDescriptor.Transient<IAgentMcpServers, MyMcpServers>());
        // Your tools, with the outside servers' over them (and over a sandbox's wrapper, if you have one).
        context.Services.Replace(ServiceDescriptor.Transient<IAgentTools>(sp => new AgentToolsWithMcp(
            sp.GetRequiredService<MyTools>(), sp.GetRequiredService<AgentMcpTools>(), sp.GetRequiredService<AgentMcpGrants>())));
        // Your outbound guard on the client AbpAgent.Mcp calls servers with.
        context.Services.AddHttpClient(AgentMcpClient.HttpClientName).AddHttpMessageHandler<MyOutboundGuard>();
    }
}

// In your context (it implements IAgentMcpDbContext and replaces it):
builder.ConfigureAgentMcp(); // agents.mcp_tools, agents.mcp_tool_calls, agents.agent_mcp_servers
```

`IAgentMcpServers` answers two things:

- **`ListAsync`**: every MCP server you have, the site's and every scope's. Each has an id, its scope (none for the
  site's), a name, a prefix (lowercase letters, digits and underscores, at most 20: its tools are `mcp__{prefix}__{tool}`),
  a status, and whether each person signs in to it with their own account.
- **`EndpointAsync(server, person)`**: its Streamable HTTP address and the headers to send. That's the shared key, or, for
  a server each person signs in to, that person's own sign-in. Throw `AgentMcpServerException` with why when you can't
  (they haven't signed in to it). AbpAgent.Mcp never keeps a credential.

The default has no servers.

## What a server offers

A scope's admin (a site admin for the site's servers) asks a server for its tools (`discover`). New ones come switched
off, gone ones go. Each keeps the server's title, description, input schema and behaviour hints: MCP 2026-07-28's
`readOnlyHint` and `destructiveHint`, which servers on abp-mcp 0.7.0 set on every tool. A tool is a read only when its
server marks it read-only and not destructive; a server that marks nothing gets no reads.

A prefix belongs to one server wherever its tools are offered: a scope's server may not take a site server's, nor the
site's a scope's.

## Skills

An admin allows a tool for skills, and only a read. A skill names it in `allowed-tools`, and calls it as the person who
asked, with the server's key or their own sign-in. The site's allowed tools are offered everywhere, a scope's only there.

## Agents

Who manages an agent gives it servers (`PUT agents/{id}/mcp-servers`): a site agent the site's, a scope's own agent the
site's and its scope's. A server everyone shares one account on may be given only by who manages that server; one each
person signs in to, by anyone who manages the agent. A run uses the sign-in of the person who started it, so a run
nobody started gets none of that server's tools.

| The server marks it | Its admin allowed it | Each person signs in | The agent's tool |
|---|---|---|---|
| read-only | yes | yes | a read: it runs, and its answer is outside content |
| read-only | yes | no | a change by the agent's settings (one account may reach beyond the person), never "Always" |
| anything else | either | either | off until turned on, asks every time, never "Always"; undo can't take it back |

## Your data

Each call is kept, never its input or output: when, for whom, the scope, the server and tool, what asked
(`skill:{key}`, `agent:{id}`), the outcome (`ok`, `error` when the tool said so, `failed` when the server couldn't be
reached) and how long it took. `AgentMcpTools` gives you:

- `CallsOfAsync(person)` for an export of someone's data;
- `DeleteCallsBeforeAsync(before, held, batch)` for your retention, sparing people under a legal hold;
- `UsesAsync(server)` before you delete a server's connection (tools allowed for skills, agents given it);
- `ForgetServerAsync(server)` after you have;
- `ForgetScopeAsync(scope, ownAgents)` for a scope deleted for good.

## Routes

| Route | What |
|---|---|
| `GET mcp-servers` | The site's servers with their tools (site admins) |
| `POST mcp-servers/{serverId}/discover` | Asks the server for its tools, as you for one each person signs in to |
| `PUT mcp-servers/tools/{toolId}` | A tool allowed for skills or taken back (`allowed`); sensitive |
| `GET mcp-servers/{serverId}/calls` | Its last 100 calls |
| `GET scopes/{scope}/mcp-servers` and the same under it | A scope's own servers, for its admins |
| `GET`, `PUT agents/{id}/mcp-servers` | The servers an agent could have, and giving them (`serverIds`); sensitive |
