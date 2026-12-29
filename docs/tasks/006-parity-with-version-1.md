---
id: 006
title: Remaining features of version 1
status: pronta
priority: média
type: feature
area: Runner
created: 2026-12-29
updated: 2026-12-29
---

## Objectivo
Version 1 is no longer needed.

## Porquê
Two applications over the same data are confusing, and version 1 only works on the PC itself.

## Âmbito
- Inclui: the list below, in this order; each item can be delivered separately.
- Não inclui: the external window, unless the user asks for it.

## Onde mexer
- Token usage: `src/usage.ts`.
- Profiles, accounts and login in the terminal: `src/accounts.ts`, `login` in `src/sessions.ts`.
- Model list and origin of the defaults: `src/models.ts`.
- Registering and archiving projects: `src/config.ts`.
- Organise mode and instruction categories: `src/prompt.ts`.
- Last choice per task, preview, paginated tasks: `src/server.ts`, `public/app.js`.

## Abordagem sugerida
1. Start with token usage: limits (010) and cost decisions depend on it.
2. Port with the corresponding tests from `test/`.
3. The runner only reads the local data today; writing it (registering projects, profiles) needs explicit commands in `IRunnerClient`, never generic file writing.
4. At the end, with approval, remove `src/`, `public/`, `test/`, `package.json` and `iniciar.cmd`, and rewrite `README.md` and `CONTEXT.md`.

## Critérios de aceitação
- [ ] Every item was checked with the user or explicitly dropped.
- [ ] No credential, token or full path is sent to the hub.

## Como verificar
- Compare both applications on the same project.
- `dotnet test server/Orchestrator.Tests`.

## Dependências / riscos / perguntas em aberto
- Do not remove version 1 without approval.
