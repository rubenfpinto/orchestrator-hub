---
id: 005
title: Isolated copies and integration in the new platform
status: pronta
priority: alta
type: feature
area: Runner
created: 2026-12-29
updated: 2026-12-29
---

## Objectivo
An agent can work in its own `git worktree` and its work can be integrated from the hub, as in version 1.

## Porquê
Several agents on one project need isolation. Limits, roles and the manager depend on it.

## Âmbito
- Inclui: creating the copy, commits, changed files, direct merge, integration agent, deleting the copy, commit rule.
- Não inclui: automatic integration without approval.

## Onde mexer
- Port `src/git.ts` and the worktree parts of `src/sessions.ts` and `src/prompt.ts`.
- `server/Orchestrator.Contracts` (`StartSessionRequest`, `SessionInfo`, `IRunnerClient`).
- `Sessions/SessionManager.cs`, `Workspace/Prompts.cs`, `Teams/TeamEndpoints.cs`.
- `web/src/pages/Project.tsx` and `Session.tsx`.
- `examples/global/core.md`, sections "Commits" and "Git".

## Abordagem sugerida
1. Follow version 1: copies in `<devRoot>/.worktrees/<Project>/<task>`, branch `orch/<task>`.
2. Change the rule: in an isolated copy the agent **may commit on its own `orch/...` branch**. In the main repository the current rule stays: no commit without a request. Merge and push always need approval.
3. Write merges and deletions to the audit log.

## Critérios de aceitação
- [ ] Two agents work at the same time on two tasks of one project without touching each other.
- [ ] A merge with conflicts is cancelled without changes and offers the integration agent.
- [ ] A merge is refused when the main repository has uncommitted changes.
- [ ] A copy with work that is not integrated is deleted only after a second confirmation.

## Como verificar
- Tests with a temporary git repository, based on the worktree tests in `test/server.test.ts`.

## Dependências / riscos / perguntas em aberto
- `global/` is local data: existing installations do not receive changes made in `examples/`. Tell the user what to change there.
