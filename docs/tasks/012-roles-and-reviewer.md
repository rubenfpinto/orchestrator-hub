---
id: 012
title: Roles, reviewer and team room
status: por-detalhar
priority: média
type: feature
area: Runner
created: 2026-12-29
updated: 2026-12-29
---

## Objectivo
Assign roles to agents and see in the team room who is doing what.

## Porquê
Core of the workflow of the user: architect, designer/frontend, developer, tests, documentation and deploy.

## Âmbito
- A role is a file with instructions, skills, model, effort and allowed tools. It is started only when needed; there are no idle agents.
- Default flow: one developer (code, tests and documentation) and one reviewer. The architect and the designer join only when the task asks for it.
- Several agents of the same role are allowed within the limits.
- Skills live in the Orchestrator, not in the project repositories, for example through `--plugin-dir`.
- Use a cheaper model where it is enough and measure the usage per role.

## Dependências / riscos / perguntas em aberto
- Depends on 005, 007 and 010.
- Model and effort per role: propose values and confirm with the user.
