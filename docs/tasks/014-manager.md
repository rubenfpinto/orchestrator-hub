---
id: 014
title: Manager per project
status: por-detalhar
priority: média
type: feature
area: Runner
created: 2026-12-29
updated: 2026-12-29
---

## Objectivo
Talk to one manager per project, who divides the work, starts the agents and reports.

## Porquê
Final goal of the platform: the user talks to the manager and joins an agent directly only when necessary.

## Âmbito
- Idle until it receives a message or an agent finishes. It resumes its conversation instead of staying active.
- It acts through an MCP server of the runner: list, start, message, stop, summary, request integration. It has no other way of starting agents.
- It receives summaries (state, commits, files), never logs. Limits are applied by the code (010).
- Starts with asking before it acts; the user accepted that managers take more control gradually. Merge and push always need approval.
- See also "Manager per project" in `docs/ROADMAP.md`, Phase 3.

## Dependências / riscos / perguntas em aberto
- Depends on 005, 008, 010 and 012.
- Define what it may do alone at each level of autonomy.
