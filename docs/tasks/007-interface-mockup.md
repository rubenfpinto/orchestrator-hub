---
id: 007
title: Interface mock-up
status: pronta
priority: média
type: feature
area: Web
created: 2026-12-29
updated: 2026-12-29
---

## Objectivo
An approved mock-up of the chat, the task board, the team room and the manager conversation, for phone and PC.

## Porquê
The user asked for a modern and functional interface. The current one is a working base, not the final design.

## Âmbito
- Inclui: navigable mock-up with sample data, one round of alternatives, record of the decisions.
- Não inclui: production code.

## Onde mexer
- `docs/design/` (chosen style: Dovetail).
- `web/src/styles.css` and `web/src/pages/` for the current interface.

## Abordagem sugerida
1. Screens: overview, team room (several agents per role, state, current task, usage), project with board, chat with the manager, chat with an agent, permission approval, file explorer, limits.
2. Design for the phone first: the most common use is answering an agent.
3. Present it to the user and write the decisions in `docs/design/README.md`.

## Critérios de aceitação
- [ ] The user approved each screen at phone and PC width.
- [ ] Tasks 008, 009, 011 and 012 were updated with what was approved.

## Como verificar
- Review with the user.

## Dependências / riscos / perguntas em aberto
- Room style: simple cards as now, or an illustrated room with desks and characters. Ask the user.
