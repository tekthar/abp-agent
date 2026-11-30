# 0003. Outside MCP servers' tools, for agents and skills

- **Status:** Accepted
- **Date:** 2026-11-30

## Context

People keep knowledge in other systems that speak the Model Context Protocol: docs, designs, tickets elsewhere. A host
lets its admins connect such servers, and wants its agents and skills to use their tools, without giving an outside
server more than a person may do and without a tool that changes something there running unasked.

The first host built this in its platform, beside its connections. The connection (the server's address, its key, a
person's sign-in) stays the host's: every host has its own connections, and AbpConnections holds them for some. What a
server offers, which tools an admin lets skills use, which servers an agent was given, and the log of calls are the same
in every host, so they come to AbpAgent, as a package of their own: **AbpAgent.Mcp**. AbpAgent itself keeps no MCP
client (ADR 0001).

The MCP 2026-07-28 revision gives each tool a title and behaviour hints (read-only, destructive, idempotent), and the
organisation's server library, abp-mcp 0.7.0, now sets them on every tool. The client takes them as they come.

## Decision

### 1. A server is the host's connection

`IAgentMcpServers` lists every MCP server the host has (the site's and each scope's), each with a name, the prefix its
tools take (`mcp__{prefix}__{tool}`, lowercase letters, digits and underscores, at most 20), its status, and whether each
person signs in to it with their own account. `EndpointAsync(server, person)` gives its Streamable HTTP address with the
headers to send: the shared key, or, for a server each person signs in to, that person's own sign-in. AbpAgent.Mcp never
keeps a credential.

### 2. What a server offers

A scope's admin (a site admin for the site's servers) asks a server for its tools. New ones are kept switched off, gone
ones go, and each keeps the server's title, description, input schema and hints. A prefix belongs to one server wherever
its tools are offered: a scope's server may not take a site server's, nor the site's a scope's.

### 3. Skills

An admin allows a tool for skills, and only one the server marks read-only (and not destructive). The skills of a scope
may name the allowed tools on the site's servers and the scope's own, through `IAgentTools.ListForSkillsAsync`; a call
runs as the person who asked, with the server's shared key or their own sign-in.

### 4. Agents

Who manages an agent gives it servers: a site agent the site's, a scope's own agent the site's and its scope's. A server
everyone shares one account on may be given only by who manages that server (a site admin for the site's, the scope's
admins for its own), as the agent would act with that account for everyone. A server each person signs in to may be given
by anyone who manages the agent, as a run uses the sign-in of the person who started it; a run nobody started gets none
of its tools.

An agent's tool from an outside server is, by what the server says and what its admin allowed:

| The server marks it | Its admin allowed it | Each person signs in | It is |
|---|---|---|---|
| read-only | yes | yes | a read within what the person may: it runs, its answer is outside content |
| read-only | yes | no | a read with one account for everyone, which may reach beyond what the person may: a change by the agent's settings (it asks unless its manager set it to run), never "Always" |
| anything else | either | either | a change elsewhere: off until turned on, asks every time, never "Always", and undo can't take it back |

The tools come through a wrapper over the host's `IAgentTools` (`AgentToolsWithMcp`), which forwards every member of the
interface, the default ones included; a test fails when one isn't.

### 5. The log

Each call is kept: when, for whom, in which scope, which server and tool, what asked (`skill:{key}`, `agent:{id}`), the
outcome (`ok`, `error` when the tool said so, `failed` when the server couldn't be reached) and how long it took; never
its input or output. The host exports a person's calls, deletes them with its retention, and forgets a scope's.

### 6. The client

ModelContextProtocol.Core 2.4.0, the SDK abp-mcp 0.7.0 is on: Streamable HTTP, one session per use, 30 seconds to
connect, through the named HTTP client `AbpAgent.Mcp`, on which the host adds its outbound guard.

### 7. Tables

`agents.mcp_tools`, `agents.mcp_tool_calls` and `agents.agent_mcp_servers`, mapped by `ConfigureAgentMcp` in the host's
context, which implements `IAgentMcpDbContext`.

## Consequences

- A host gets outside tools with one seam; its connections stay where they are.
- What a server says decides what a tool may do, so a server that marks nothing gets no reads: its tools ask every time.
- The product's own MCP server is the host's (abp-mcp), unchanged by this package.
