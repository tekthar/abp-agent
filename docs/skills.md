# Skills

A skill is a folder of know-how a model follows: instructions, the read-only tools it may use, and, when it answers in a
shape, the JSON Schemas of what it takes and gives, with examples that test it. A skill runs as whoever asks, reads only,
and has no agent behind it. People try one, your code runs one (`AgentSkills.RunAsync`), and agents call one as a tool.
The decision is [ADR 0002](adr/0002-skills.md).

## A skill's folder

```
triage/
  SKILL.md             frontmatter, then the instructions
  input.schema.json    what a caller passes (optional)
  output.schema.json   what it gives back, checked (optional)
  examples/*.json      its tests
  references/*.md      context the model reads (.md .txt .json .csv .yaml .yml .html .xml)
```

```markdown
---
name: triage
description: Sorts a ticket by priority. Use it when a ticket comes in.
model: fast
allowed-tools: [get_ticket]
en_name: Triage
ar_name: فرز
---

Read the ticket and say its priority: low or high. An outage is high.
```

- `name` is the folder's name: lowercase letters, digits and dashes, at most 64.
- `description` says what it does and when to use it (at most 1,024 characters).
- `model` is an alias your models know (`fast`, `smart`) or a model's id; `smart` when it's left out.
- `allowed-tools` are tools your host offers skills (`IAgentTools.ListForSkillsAsync`), each one that only reads.
- `{lang}_name` and `{lang}_description` name it in other languages.

An example is `{ "input": ..., "output": ..., "match": "exact" | "schema" | "fields", "fields": [...] }`: the whole
output, only that it meets the output schema, or the named fields. Its expected output must meet the output schema.

Limits: SKILL.md 100 KB, another file 256 KB, the folder 1 MB, 50 examples, 20 references, 200 skills a repository
(`Agents:Skills:MaxSkills`).

## Where they come from

In a scope, by key, the first that has a good version wins:

1. the scope's own repository, while a site admin lets the scope have one (`PUT skills/scopes/{scope}`);
2. the site's repository;
3. your own skills (`IAgentSkillBundles`), shown with the origin you give them (`plugin:notes`).

A repository is an address, a connection that signs in (none for a public one), a branch and a folder. It syncs every
five minutes (`Agents:Skills:SyncEvery`), on "sync now", and when you call `AgentSkillSources.SyncMatchingAsync` with the
addresses a push changed. A skill a newer commit broke keeps running its last good version, with the problem shown beside
it; a fetch that fails keeps everything as it was and says why on the source.

A skill can be tried or tested at a branch, tag or commit of its repository (`version`), so a pull request's version is
checked before it's merged.

## Hosting them

Skills need only your models and your tools:

- **`IAgentModels`** gets `OutputSchema` on a request when a skill answers in a shape. Give your provider's structured
  answers when it has them; AbpAgent checks the answer either way and asks once more with the reason.
- **`IAgentTools.ListForSkillsAsync(scopeId)`** lists the tools a skill may name in a scope, switched on; the default is
  your agents' list. **`RunForPersonAsync(name, input, caller)`** runs one read-only as the person (`caller.PersonId`),
  in the scope, with no agent behind it; the default runs none. A wrapper over your tools (a sandbox's) must pass both on.

For repositories, give **`IAgentSkillRepositories`**: your git. AbpAgent never runs git or holds a credential. It names
a mirror per source (`skills-{id}`), and asks you to fetch it with the source's connection, resolve a ref, list a folder
at a commit, read a file and its history, and delete the mirror on every server when a source goes. `HoldAsync` holds a
name for the whole site so one sync of a source runs at a time; the default holds it on this server only.

Map the tables with `ConfigureAgents` as before: `agents.skill_sources`, `agents.skills`, `agents.skill_runs` and
`agents.skill_scopes`, and add their `DbSet`s to your context.

## Agents

An agent sees each skill in effect where it runs as a tool, `skill__{key}`, off until its manager turns it on. It runs
as the person who started the run, and its answer counts as outside content. `Agents:Skills:OfferToAgents` turns this
off. A tool of yours with the same name wins.

## Runs

Each run is kept: who, where, the item, what asked (`try`, `test:{example}`, `agent:{id}`, your caller), the origin and
commit, the outcome (`ok`, or the refusal's code), the time, the tokens, the cost and the tool calls. Its input and output
are not kept. A refusal is `AgentSkillRefusedException` with a code: `no_skill`, `bad_input`, `bad_output`, `tool`, or
your models' own (`over_limit` is 429 over HTTP; the rest are 400, `AbpAgent:SkillRefused`, with the code as details).

## Audit

`agent.skills-source` when a repository is set or removed; `agent.skills-allowed` when a site admin lets a scope have its
own or stops it.
