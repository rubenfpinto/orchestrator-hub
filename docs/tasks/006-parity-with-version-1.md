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
- Inclui: the check by the user and the removal of version 1.
- Não inclui: the external window, unless the user asks for it.

## Onde mexer
- Version 1: `src/`, `public/`, `test/`, `package.json`, `iniciar.cmd`.

## Abordagem sugerida
1. All features are implemented and described in "Online platform" of `docs/CONTEXT.md`: token usage, profiles and login, model list, registering and archiving projects, Organise mode, instruction categories, preview, last choice per task and paginated tasks.
2. The hub and the runner were connected to the data folder of version 1 on 2026-12-30: six real projects were read (context, changes, files, accounts) and nothing changed on disk. No agent was launched on them yet.
3. The user checks them on real projects, with a real agent. Port or drop whatever is missed.
4. At the end, with approval, remove `src/`, `public/`, `test/`, `package.json` and `iniciar.cmd`, and rewrite `README.md` and `CONTEXT.md`.

## Critérios de aceitação
- [ ] Every item was checked with the user or explicitly dropped.
- [ ] No credential, token or full path is sent to the hub.

## Como verificar
- Compare both applications on the same project.
- `dotnet test server/Orchestrator.Tests`.

## Dependências / riscos / perguntas em aberto
- Do not remove version 1 without approval.
