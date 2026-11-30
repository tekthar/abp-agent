# 0002. Skills: folders from a repository, run as whoever asks

- **Status:** Accepted
- **Date:** 2026-11-30

## Context

A skill is a small, checked piece of know-how: instructions for a model, the read-only tools it may use, and, when it
answers in a shape, the JSON Schemas of what it takes and gives, with examples that test it. People call one directly
(to try it), a host's processes call one (a workflow step that only routes), and agents call one as a tool.

The first host kept skills beside its agents, in its own platform, with their own runner: a skill runs as whoever calls
it, reads only and answers in a schema, with no agent behind it. A second host wants agents and skills both. Skills
come to AbpAgent so it has them too, and they keep their own runner beside the agents' loop rather than becoming a run.

## Decision

### 1. A skill is a folder

```
SKILL.md             frontmatter (name, description, model, allowed-tools, {lang}_name...), then the instructions
input.schema.json    what a caller passes (optional)
output.schema.json   what it gives back, checked (optional: without it, the skill answers in words)
examples/*.json      { "input", "output", "match": "exact" | "schema" | "fields", "fields": [...] }: its tests
references/*         text files the model gets as context
```

The folder's name is the skill's key (lowercase letters, digits and dashes, at most 64) and SKILL.md's `name` must be
the same. Limits: SKILL.md 100 KB, any other file 256 KB, the folder 1 MB, 50 examples, 20 references. A skill's
tools must each be one the host offers and only read. A problem is said in words, for whoever fixes the repository.

### 2. Where skills come from, and which one wins

For a scope, in this order, by key:

1. **The scope's repository**, while the site lets the scope have one (`AgentSkillScope.OwnSkills`, a site admin's
   switch).
2. **The site's repository.**
3. **The host's own skills** (`IAgentSkillBundles`): skills its code or its plugins ship, read and checked the same way.

A repository is an address, a connection that signs in (none for a public one), a branch and a folder. A sync fetches
it, reads the branch's commit, and reads every skill folder under the folder: a skill that changed is read again, one a
newer commit broke keeps its last good version with the problem beside it, one gone from the branch is gone. A fetch
that fails changes nothing but the source's error. Sources sync on a worker (`AgentSkillOptions.SyncEvery`, 5 minutes),
on "sync now", and when the host says a repository changed (`AgentSkillSources.SyncMatchingAsync`). One sync of a source
at a time on the whole site (`IAgentSkillRepositories.HoldAsync`).

A skill can be tried and tested at any branch, tag or commit of its repository, so a pull request's version can be
checked before it's merged.

### 3. Running one

`AgentSkills.RunAsync` runs a skill as the person who asks, in a scope:

1. The input is checked against the input schema.
2. The model gets the instructions and references as its system text, and the input as data, never as instructions.
   It may call the skill's tools, each run read-only as that person, for up to six rounds.
3. A skill with an output schema then answers in it (a separate turn when it had tools). An answer that doesn't meet
   the schema is sent back once with the reason, then refused (`bad_output`).

Each run is kept (`AgentSkillRun`): who, where, the item, what asked, the origin and commit, the outcome, the time, the
tokens, the cost and the number of tool calls. Its input and output are not kept: they stay with whoever asked.

An agent sees each skill in effect where it runs as a tool, `skill__{key}`, off until its manager turns it on, a read
whose answer counts as outside content (`AgentToolReach.Outside`). It runs as the person who started the run.

### 4. Seams

| Seam | What it answers | Default |
|---|---|---|
| `IAgentSkillRepositories` | a repository's mirror: fetch it with a connection, resolve a ref, list a folder at a commit, its history, read a file; a connection's scope and name; a site-wide hold for a sync | none: no repositories, only the host's own skills |
| `IAgentSkillBundles` | the host's own skill folders, by origin | none |
| `IAgentTools.ListForSkillsAsync` / `RunForPersonAsync` | the tools a skill may name in a scope, and one run read-only as a person | the agents' list; no tool runs |
| `AgentModelRequest.OutputSchema` | an answer in a JSON Schema's shape | none: words |

Rights reuse `IAgentRights`: a site admin manages the site's repository and which scopes may have their own; a scope's
admin manages the scope's. Seeing a scope's skills and trying one needs only to be in the scope (`IAgentScopes`).

### 5. Dependencies

Checking JSON Schemas needs a library: AbpAgent takes **JsonSchema.Net** (MIT; with Json.More.Net and
JsonPointer.Net). This amends ADR 0001's list. `AbpAgent.Contracts` stays plain .NET.

### 6. Tables

`agents.skill_sources`, `agents.skills`, `agents.skill_runs` and `agents.skill_scopes`, mapped by `ConfigureAgents` like
the rest. A host moving its own skills over copies its rows into them in its own migration.

## Consequences

- A host gets skills with nothing but `IAgentModels` and `IAgentTools`; repositories and its own skills are optional.
- Git stays the host's: AbpAgent never runs git or holds a credential, it reads through the seam.
- Outside tools a skill names are whatever the host's tool list has. When outside servers come to AbpAgent, they join
  that list without changing skills.
- Skills keep their own loop. It shares code with the agents' only if the two drift apart.
