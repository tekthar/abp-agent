# Changelog

All notable changes to AbpAgent are written here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the packages follow
[Semantic Versioning](https://semver.org/spec/v2.0.0.html): before 1.0, a minor version may change the API.

## [Unreleased]

## [0.11.2] - 2026-12-01

0.11.1 was tagged but never published: its release run stopped at the OpenAPI check (the document names the version).
0.11.2 is that release.

### Fixed

- In a host whose stores refuse writes in an act that may only read, an outside call's log, a skill's run and a skill's
  model calls were refused with the act: an agent's read of an outside server, or a skill it ran, failed with the host's
  refusal. `IAgentActingScope.Keeping()` (a default member: nothing) lets the package's own records through, and
  AbpAgent.Mcp and skills keep theirs in it; a tool's own writes stay under the act.

## [0.11.0] - 2026-11-30

### Added

- **AbpAgent.Mcp** ([ADR 0003](docs/adr/0003-outside-mcp-tools.md), [docs/mcp.md](docs/mcp.md)): outside MCP servers'
  tools for agents and skills. The servers stay the host's connections (`IAgentMcpServers`: every server, and an endpoint
  with the shared key or a person's own sign-in; none by default). AbpAgent.Mcp keeps what each server offers, with MCP
  2026-07-28's titles and hints (a read is read-only and not destructive), which tools an admin allows for skills (reads
  only), which servers each agent was given (a shared one only from who manages it), and a log of calls with exports,
  retention, a server's and a scope's forgetting. `AgentToolsWithMcp` puts them over the host's `IAgentTools`, forwarding
  every member. Its client is ModelContextProtocol.Core 2.4.0 (the SDK abp-mcp 0.7.0 is on), through the HTTP client
  `AbpAgent.Mcp`, where the host adds its outbound guard. Routes: `mcp-servers`, `scopes/{scope}/mcp-servers`,
  `agents/{id}/mcp-servers`; audited `agent.mcp-tool` and `agent.mcp-servers`. Three tables: `mcp_tools`,
  `mcp_tool_calls`, `agent_mcp_servers`.

### Changed

- The agents' route prefix, OpenAPI group and sensitive check reach every controller on `AgentControllerBase`, those of
  packages built on AbpAgent.HttpApi (AbpAgent.Mcp's) included.
- A site agent's tools page (`agents/{id}/tools`) lists what it gets at the site: the host is asked with
  `AgentToolsFor.ScopeId` = `Guid.Empty`, so it shows the site's skills and outside tools too.

## [0.10.0] - 2026-11-30

### Added

- Skills ([ADR 0002](docs/adr/0002-skills.md), [docs/skills.md](docs/skills.md)): folders of know-how a model follows,
  run as whoever asks, read-only, answering in a JSON Schema's shape when they have one, with examples as tests.
  - From a scope's repository (while a site admin lets the scope have one), the site's, then the host's own
    (`IAgentSkillBundles`), by key. A repository syncs every five minutes (`Agents:Skills:SyncEvery`), on "sync now" and
    on `AgentSkillSources.SyncMatchingAsync`; a skill a newer commit broke keeps its last good version with the problem.
  - `AgentSkills`: the skills in effect, a scope's list and a skill's page, `RunAsync` (refusals are
    `AgentSkillRefusedException` with a code), tests at a branch, tag or commit, and each run kept without its input or
    output (`agents.skill_runs`).
  - Agents see the skills in effect where they run as tools, `skill__{key}`, off until turned on, run as the person
    who started the run (`Agents:Skills:OfferToAgents`).
  - Routes: `skills`, `skills/source`, `skills/scopes`, `skills/{key}` (`history`, `try`, `test`, `runs`), and the same
    under `scopes/{scope}/skills` for a scope's admins. Setting a repository and letting a scope have one are sensitive.
  - Audited: `agent.skills-source`, `agent.skills-allowed`. Errors: `AbpAgent:SkillRefused` (400, the refusal's code in
    the details) and `AbpAgent:TooManyRequests` (429).
- Seams for skills: `IAgentSkillRepositories` (the host's git: AbpAgent never runs git or holds a credential;
  `HoldAsync` holds a sync site-wide, this server's only by default), `IAgentSkillBundles`,
  `IAgentTools.ListForSkillsAsync` and `IAgentTools.RunForPersonAsync` (a tool run read-only as a person, with no agent;
  by default the agents' list and none), and `AgentModelRequest.OutputSchema` (an answer in a shape).

### Changed

- **Breaking for hosts:** `IAgentsDbContext` has four more tables (`SkillSources`, `Skills`, `SkillRuns`,
  `SkillScopes`, in the `agents` schema): add the `DbSet`s and a migration.
- A wrapper over a host's `IAgentTools` (a sandbox's) must pass `ListForSkillsAsync` and `RunForPersonAsync` on to the
  host's: an interface's default methods aren't forwarded by themselves.
- AbpAgent now needs JsonSchema.Net (with Json.More.Net and JsonPointer.Net), to check skills' schemas; ADR 0001's list
  is amended.

## [0.9.0] - 2026-11-27

### Added

- Deleting all of a person's chats at once, as deleting one does (their runs keep who, when and each step's outcome):
  `AgentChatService.DeleteAllAsync` for the person (`DELETE chats`), `DeleteAllForAsync` for a site admin about someone
  else (`DELETE people/{personId}/chats`, sensitive, audited `agent.chats-deleted`), for an account deactivated or
  deleted without being erased, and `ForgetPersonAsync` for the host. Their going runs stop first, their questions
  closed; a chat whose run is in the middle of a step waits for it (`AgentChatsDeleted.StillGoing`).

## [0.8.0] - 2026-11-27

### Added

- A scope deleted for good: `AgentScopeForgetting.ForgetScopeAsync(scopeId, key)`, for the host to call from the event
  that says a scope is gone (a project purged). Everything agents keep of it goes: its own agents with everything of
  theirs, the site agents it took on and its place among the scopes one is offered to, the runs there with their steps,
  the questions and standing permissions there, the chats there with their events, the notes kept there and the agents'
  graphs there (`IAgentMemoryGraph.ForgetScopeAsync`, which AbpAgent.Graphiti answers with graphiti-net's
  `ClearDataAsync`). Runs going there are told to stop first. It returns `AgentScopeForgotten` (how many of each, and
  the own agents' accounts), is audited once (`agent.scope-forgotten`), and a second call lets go of nothing more.
- `IAgentAccounts.RetireAsync`: an agent's account whose agent is gone, for the host to turn off for good, kept so
  history still names it. The default leaves the account as it is.

## [0.7.0] - 2026-11-27

### Added

- Allowing an agent ahead of time: `AgentPermissionService.AllowableAsync` lists, by scope, the agents a person may
  chat with there and the tools "Always" could answer for them (the host's own that change things and ask first by
  the agent's settings, not a plugin's nor one that asks every time), and `GiveAsync` gives those as standing
  permissions; over HTTP, `GET me/permissions/allowable` and `POST me/permissions` (a sensitive action). A run that
  read outside content or beyond its scope still asks.
- A standing permission says its tool's title (`AgentPermissionInfo.ToolTitle`), who made the agent (`MadeBy`) and the
  agent's name by language (`AgentNames`).

### Changed

- Taking a standing permission back with no tool (`RemoveAsync`, `POST permissions/remove` without `tool`) takes back
  every one the person gave the agent in the scope, each audited as before.

## [0.6.3] - 2026-11-16

### Fixed

- The HTTP API's controllers hold no unit of work around the services, which commit each step themselves, as a host's own
  controllers do. Answering a chat's question through the API queued its run inside the request's transaction; the run,
  started on this server at once, found its old state and did nothing, so with a host's queue that doesn't look for
  queued runs (a job per run) it stayed queued.

## [0.6.2] - 2026-11-16

### Fixed

- The HTTP API answers a refusal as ABP's JSON error, with its status, on every action, whatever the caller accepts.
  ABP's own filter did so for a file (a run's export) or a stream (a chat's events) only when the caller accepted
  JSON, so a download (`Accept: */*`) or a script got a 500 where it should have got 403 or 404.

### Added

- `docs/openapi/abpagent.json`: the HTTP API's OpenAPI document, which the sample serves at `/openapi/abpagent.json` and a
  host test keeps current, for screens to generate their types from (`@abpjs/ui`'s agent area).

## [0.6.1] - 2026-11-14

### Added

- `[AgentSensitive]` on the HTTP API's actions that change agents or the site's switch, or hand out a run's data (the
  switch, making, changing, pausing and resuming agents, a scope's agents and taking them on, forgetting a note, a
  run's export, removing a standing permission), and `AgentHttpApiOptions.Sensitive` (`Action<ActionModel>`), where a
  host adds its own check to them, a step-up sign-in say, as AbpAi.HttpApi's `[AiSensitive]` does. Nothing changes
  until a host sets it (asked for by WrenAI enterprise for Insight).

## [0.6.0] - 2026-11-14

The agents' HTTP API, as a package. Nothing for a host to migrate; a host that serves its own agents' routes can keep
them while its screens move.

### Added

- `AbpAgent.HttpApi` (`AbpAgentHttpApiModule`, opt-in): AbpAgent's services over HTTP under one prefix
  (`Agents:HttpApi:RoutePrefix`, `api/agent` by default), so every host has the same API and hosts can share screens
  (`@abpjs/agent`). It serves agents and the site's switch, a scope's agents, runs on items with their steps
  and a JSON export, questions and answers, standing permissions, the tools an agent may be given, memories and the
  graph, and a person's chats with live server-sent events (`Last-Event-ID` resumes). The host says who calls
  (`IAgentHttpCaller`; the default is ABP's signed-in user) and may put the routes in their own OpenAPI group
  (`Agents:HttpApi:OpenApiGroup`). `AbpAgent:Forbidden` answers 403 and `AbpAgent:Conflict` 409. docs/http-api.md has
  the routes. The sample host serves it, with two host tests.

## [0.5.4] - 2026-11-14

### Fixed

- An agent's model and embedding calls said only the agent's account, so a host's AI counted none of them for the
  person who asked: their usage showed nothing, and per-person limits never applied. `AgentModelRequest.StartedBy` and
  `AgentEmbedRequest.StartedBy` now carry the person: who started the run (null when the system did), or for an
  agent's graph memory, whose run kept the note. AbpAi.Agents 0.7.1 counts the call for them by default.

## [0.5.3] - 2026-11-13

### Fixed

- A change on an item in another scope counted as beyond the run's scope, whatever the item's kind says, so it asked
  every time and marked the run wide, though reading the same item didn't: a record's run changing an asset the
  record names (an asset lives in its schema's scope) asked despite the tool being set to run (found by Toda's assets
  e2e). The change's item kind now decides, as for a read (`IAgentItemKind.BroughtAsync`); a change that names no item,
  only another scope, is beyond as before.

## [0.5.2] - 2026-11-13

### Fixed

- A host with no item kinds (no `IAgentItemKind`) offered an agent with its memory on `remember`, `recall` and
  `forget`, and told it about memory in its persona, though every note needs an item and each call could only fail.
  Memory's tools and words are now offered only when the host has item kinds (found by Insight).

## [0.5.1] - 2026-11-13

### Fixed

- A tool that changes things only in a place of the agent's own in the run's scope (`AgentToolReach.Inside`, such as
  AbpSandbox's tools) counted as one whose landing can't be told, when its input named no item or scope: it marked the
  run as reaching beyond its scope and asked every time, whatever the agent's settings. It now lands in the run's scope,
  unless its input names another, and follows the settings like any tool there. A tool with the default reach that names
  nowhere still asks (fail closed).

## [0.5.0] - 2026-11-13

Browsing an agent's graph. Nothing for a host to migrate.

### Added

- `AgentMemoryService.GraphAsync`: an agent's graph in one scope for its admins, to browse with no model calls. It gives
  the things (those whose names or facts have the words, when given; most connected first, at most 200), and around one
  thing its facts, the things they reach, and the notes they came from (`AgentGraphPage`, `AgentGraphView`,
  `AgentGraphThing`, `AgentGraphLink`, `AgentGraphNote`), and how many of the scope's notes aren't in the graph yet. It
  follows recall's rule: a fact shows only when the reader may read every note it came from; a thing, when a note they may
  read names it, with its summary only when they may read every note that names it; facts left out are counted.
- `IAgentMemoryGraph.LookAsync` and `IAgentMemoryGraph.Why`, with defaults, so another graph implementation still builds;
  `AgentGraph` (AbpAgent.Graphiti) reads its tables for them.
- `AgentActing.ChatId`: the chat a run answers in, for a tool that keeps something between a chat's turns.

## [0.4.0] - 2026-11-13

Graph memory. What a host changes: a migration for four new `agent_memories` columns (`GraphedAt`, `GraphEpisode`,
`GraphFailures`, `GraphLeasedUntil`); to have the graph, depend on `AbpAgentGraphitiModule` (package `AbpAgent.Graphiti`),
give `IAgentEmbeddings`, and run PostgreSQL with pgvector. Without it, nothing changes.

### Added

- `AbpAgent.Graphiti`: agents' memory as a temporal knowledge graph, with graphiti-net 0.1.0 on PostgreSQL and pgvector.
  Each note an agent keeps is read, after its run, into the things it names and the facts between them, in a graph per
  agent per scope (`agent-{agent}-{scope}`); recall also gives the facts that match, each with the notes it came from,
  only when the run's person may read every one of them now. The graph's tables are made at start in their own schema
  (`Agents:Graph:Schema`, `agents_graph`); without pgvector, or on a read-only replica, it stays off and agents keep their
  notes. Its model calls go through `IAgentModels` as the agent's account (purpose `agent:{key}:memory:{prompt}`), its
  embeddings through `IAgentEmbeddings` (`Agents:Graph:EmbeddingAlias`, `embed`; `Dimensions`, 1024). A forgotten,
  deleted or erased note leaves recall at once and the graph at the next sweep (strict removal). One write at a time per
  graph, across servers (a PostgreSQL advisory lock).
- `IAgentEmbeddings`, `AgentEmbedRequest` and `AgentEmbedding`: a host's embedding models; the default has none.
- `IAgentMemoryGraph`, `AgentGraphRecall` and `AgentGraphFact`: the seam recall asks, when a graph is there.
- `AgentMemory.GraphedAt`, `GraphEpisode`, `GraphFailures` and `GraphLeasedUntil`.

## [0.3.1] - 2026-11-12

### Fixed

- An application with no generic host (an ABP integrated test, a console host made with `AbpApplicationFactory`) couldn't
  make `AgentRunHere`, so nothing that queues a run could be made either: 0.3.0 took `IHostApplicationLifetime` in its
  constructor. It's optional now; with no host, a chat's run started here stops when the application's services are
  disposed.

## [0.3.0] - 2026-11-12

Live chats (A1). What a host changes: map the new table (`IAgentsDbContext.AgentChatEvents`, `agents.agent_chat_events`)
and the new column (`agent_runs.ErrorCode`) and add a migration; serve `AgentChatService.EventsAsync` as server-sent
events (see docs/hosting.md, "Live chats"); optionally stream from your model with `IAgentModels.StreamAsync`.

### Added

- `IAgentModels.StreamAsync`, with a default that calls `CompleteAsync`: the Messages API's events, then
  `AgentModelEvent.Finished` with the whole reply. The runner streams every model turn through it.
- Chats' events: `AgentChatEvent` (`agents.agent_chat_events`), `AgentChatEventTypes` (`turn`, `text`, `step`,
  `question`, `run`, `ping`) and `AgentChatService.EventsAsync`, which checks the chat is the actor's, then gives its
  events in order while a run goes, resumable after an event's id. A chat's events go when its next run starts, when it's
  deleted or its person erased (`AgentChatService.ForgetAsync`), and after a day.
- `AgentTextStream`: a reply's text a Markdown block at a time (and a plain paragraph a sentence at a time), each piece
  cleaned before it's given, and given only if what's been given with it still cleans to itself.
- A chat's run starts on the server that took its message when there's room (`AgentRunHere`,
  `AgentsOptions.ChatRunsStartHere`, on by default), holding its lease; a run whose lease ran out with no job goes back
  to the queue (`AgentRunLine.QueueWaitingAsync`).
- `AgentsOptions.ChatEventsPoll` (half a second) and `ChatEventsMost` (ten minutes).
- `AgentRun.ErrorCode` and `AgentRunInfo.ErrorCode`: what kind of error ended a run, for a host to say in its people's
  language (`AgentRunErrorCodes`: `model_failed`, `broke_off`, `limits`, `run_cost`, `tool_failures`, `held`, `server`;
  or the host model's own refusal code, or the code a stream's `error` event gave as its `type`). A chat's `run` event
  carries it as `code`; its `step` and `question` events carry the step's `id`, never its input or output.

### Changed

- Any exception from the host's model, not only `AgentModelRefusedException`, ends the run Failed with "The model
  didn't answer: its call failed (…)", and a stream that breaks off ends it with "The model's reply broke off (code)."; the
  provider's own words are only logged, and neither keeps an answer. A server stopping still leaves the run to be taken
  over.
- The package's worker renews a run's lease while it works it, not only between turns, so one long turn on a site with
  several servers isn't taken over by another midway.
- Chats' events past a day go with the transcripts' sweep too, so they never outlive a run's transcript.

### Fixed

- `AgentText.Clean` left a link uncleaned in a list item when its text was `x`, `X` or a space (`- see [x](address)`):
  Markdig read it as a task list's checkbox, where a browser reads a link. The cleaner no longer reads task lists, so
  every `[x](address)` is a link to it, and is cleaned.

## [0.2.1] - 2026-11-12

### Fixed

- Making an agent (`CreateSiteAsync`, `CreateForScopeAsync`) now keeps the `AgentChange.Memory` and
  `AgentChange.Limits` it is given. Before, only `UpdateAsync` applied them, so an agent made with `Memory = false`
  still kept memories, and its own limits waited for a change. A host that changed them right after making the
  agent can drop that call.

## [0.2.0] - 2026-11-10

The first release as AbpAgent, from its own repository, https://github.com/tekthar/abp-agent. The releases below
were published under the old ids.

### Changed

- **Renamed to AbpAgent**, so the package names no product it came from (docs/adr/0001-independent-of-any-host.md).
  What a host changes:
  - packages: `Toda.Agents.Contracts` is now `AbpAgent.Contracts`, `Toda.Agents` is now `AbpAgent`;
  - namespaces follow (`using AbpAgent;`, `using AbpAgent.Contracts;`), and `TodaAgentsModule` is now
    `AbpAgentModule`;
  - error codes: `Toda.Agents:Forbidden` is now `AbpAgent:Forbidden`, `Toda.Agents:Conflict` is now
    `AbpAgent:Conflict`. Clients that match on the code need the new one;
  - `AgentsOptions.ProductName` defaults to "this system" instead of the old product's name: set your own;
  - the host tests' server is named by `ABPAGENT_TEST_POSTGRES` (was `TODA_AGENTS_TEST_POSTGRES`).
  Nothing in the database changes: the tables stay in the `agents` schema, so a migration added after the rename is
  empty. Comments no longer cite design records the repository doesn't ship; `docs/adr/0001` is the one it does.

### Added

- A name check in CI (`scripts/check-names.sh`): a former host's name in the sources, docs or packages fails the build.

- Limits: an agent's own run limits (`AgentRunLimits`: turns, tool calls, minutes, cost per run, the site's where null;
  `AgentsOptions.MaxRunCost`), runs at once per agent and on the site (`MaxRunsAtOncePerAgent`, `MaxRunsAtOnce`: the
  rest wait queued and start as others end), a person's runs not ended (`MaxWaitingPerPerson`), a tool call's timeout
  (`ToolTimeout`) and a stop after failed calls in a row (`MaxToolFailuresInRow`); `AgentService.UsageAsync` and
  `SpentThisMonthAsync`; `IAgentSite.WhyNotOnAsync`, defaulted, for a host that wants something before agents go on.
- Memory: `AgentMemory` (`agents.agent_memories`, a new `IAgentsDbContext.AgentMemories`), the agent's own tools
  `remember`, `recall` and `forget`, an item's newest memories given at a run's start, and `AgentMemoryService` for
  admins (list, delete) and erasure. A memory reaches only runs whose person may read its item; a run that read beyond
  its scope keeps none; one kept after outside content marks the run it reaches. The agent's `Memory` setting, on by
  default; `IAgentItemKind.NeighboursAsync`, defaulted, lets recall look near an item's links.
- Chats: `AgentChat` (`agents.agent_chats`, a new `IAgentsDbContext.AgentChats`), `AgentChatService`
  (places, list, start, send, get, post, delete, and `ForgetAsync` for erasure), the trigger `AgentTriggers.Chat`, and
  `AgentRun.ChatId` and `PostedAt`. A chat's run gets the chat so far, starts marked as its earlier runs were, and keeps
  its reply in the chat until the person posts it. `AgentRunInfo` now carries `Prompt` (for transcript readers),
  `ChatId` and `PostedAt`; `AgentRunStepInfo.Writes` says whether a step could change things. The sample host has the
  routes and two host tests.
- What a step needs before it ends: `IAgentExitChecks` and `AgentExitCheck`. A run with a cause asks the host
  before it ends by an exit; `finish_step` is refused with what's missing, and a final answer is answered with it, at
  most `AgentRunner.MaxReminders` times. With no host check registered nothing changes. The sample host has one, with a
  host test.
- Every agent's instructions say where its work goes: each place the request names, with its tools, then a short note;
  with none named, the answer is the work.
- Tools that reach outside: `AgentToolReach.Outside` marks the run as having read outside content and nothing
  beyond its scope; `AgentTool.AlwaysAsks` makes a change undo can't take back ask every time, never allowed for the run
  or always; `AgentTool.OptIn` offers a tool only once the agent's settings name it.
- `IAgentTools.ListAsync(AgentToolsFor, ct)`, defaulted, lists the tools for one run (its agent, scope and the person
  who started it), and `AgentActing` carries `AgentId`, `ScopeId` and `StartedBy`.
- An agent's picture: `AgentPerson.Picture`, `IAgentAccounts.SetPictureAsync` (the default refuses) and
  `AgentService.SetPictureAsync`, for whoever administers the agent.
- The sample host has an outside read and an outside change, with a host test.
- `IAgentAccounts.CreateAsync` with the account's name in other languages, and `IAgentAccounts.RenameAsync`, both with
  defaults (the account is made with one name and kept as made), so a host that implements neither keeps working. An
  agent's account is made with the agent's names, the name as written being its English one (else its first), and is
  renamed when an update changes the agent's names.

### Security

- A run's answer is cleaned as it's kept and as it's read, as the copy it posts is: an image from elsewhere it was
  steered into writing no longer loads where the answer is drawn.
- A change beyond the run's scope asks before it runs: its item, or the `project` it makes something in, is looked up
  first and the run is marked as reaching beyond its scope, so neither the agent's settings nor a standing permission
  lets it through.
- Item keys in a tool's answer are read from `record` too, and a tool that reads only inside a scope marks the run as
  reaching beyond it when its input names another scope.
- Where a change lands is asked of the item kinds (`IAgentItemKind.ScopeNamedAsync`, defaulted), for a change that
  names no item: a host's change whose landing can't be told counts as beyond the run's scope, and asks.
  "Allow for this run" names the landing scope's key when the change names no item.
- `AgentToolReach.Named`: a tool that reads the scope its input names marks the run when that isn't the run's scope,
  or when it names none.

## [0.1.0-preview.1] - 2026-11-03

The first release as packages, after agents ran in Toda on its records and assets.

### Added

- `Toda.Agents.Contracts`:
  - the seams a host gives: `IAgentAccounts`, `IAgentRights`, `IAgentScopes`, `IAgentItemKind`, `IAgentTools`,
    `IAgentModels`, `IAgentActingScope`, `IAgentRunQueue`, `IAgentEvents`, `IAgentAudit` and `IAgentSite`;
  - the actor (`AgentActor`), items (`AgentItemRef`, `AgentItemAccess`, `AgentBrought`), tools (`AgentTool`,
    `AgentToolReach`) and the model's request and reply;
  - keys that go to the kind they are, for hosts whose kinds' keys can look alike: `IAgentItemKind.Claims` (an object's
    shape) and `AgentTool.ItemKind` (the tool's kind), both off by default;
  - the host's chain of automation handed back with every act (`AgentActing.Chain`), and a day's cap told to the host
    (`IAgentEvents.RunsCappedAsync`, `AgentRunsCapped`).
- `Toda.Agents`, the ABP module:
  - `AgentService`: agents for the site or a scope, offered and taken on with a role, paused, and the site's switch
    under the operator's gate (`Agents:AdminsMayEnable`);
  - `AgentRunService`: asking an agent about an item, starting a run for a trigger (an assignment, a mention, a rule,
    a schedule, a workflow step) by a person or the system, once per cause, reading a run as each reader may,
    stopping it, and getting it ready to undo; one run per agent per item at a time;
  - `AgentStart`: a workflow step's exits (`Exits`, chosen with `finish_step`), the host's chain (`Chain`), the change
    set of the act that caused it (`CausedInChangeSet`: an agent's own act never starts it), rights the host lends a run
    no person started (`ActorId`, a rule's actor), and a sender from outside the team (`Sender`);
  - a day's caps: the runs one agent may start (`MaxRunsPerAgentPerDay`, 200) and one sender (`MaxRunsPerSenderPerDay`,
    20); past them no run starts and the host is told;
  - asking first: a write that may not run without a person asks the run's starter (or the agent's responsible
    person), and the run waits; allow, allow for this run, always allow or refuse; a timeout; questions and standing
    permissions (`AgentQuestion`, `AgentPermission`). "Always allow" only for the host's own tools; in a run no person
    started, whoever may change the agent's settings may give it, and it sets the tool to run;
  - `AgentPermissionService`: a person's standing permissions and an agent's, and taking one back, audited; taking an
    agent off a scope removes them there; each step says what let it run (`AgentRunStep.Allowed`, `AgentAllowances`);
  - `AgentRunner`: a turn at a time, the run's limits (its time leaves out waits for answers), the safety rules, steps
    written before and after;
  - `AgentText`: the Markdown cleaner for what agents write;
  - the run queue (`AgentRunWorker`), transcripts let go (`AgentTranscripts`), and the EF Core model
    (`ConfigureAgents`, schema `agents`).
