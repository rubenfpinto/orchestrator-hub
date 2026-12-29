---
id: 008
title: Chat view and remote approvals
status: por-detalhar
priority: alta
type: feature
area: Web
created: 2026-12-29
updated: 2026-12-29
---

## Objectivo
Talk to an agent in a chat and approve its permission requests without using the terminal.

## Porquê
The terminal is uncomfortable on a phone.

## Âmbito
- Build the conversation from the files Claude Code writes; `src/usage.ts` shows where they are and how to read only the new part.
- Send messages through the terminal, as today. The terminal stays available as a second view.
- Study the permission hook of Claude Code, so that an approval is a structured answer and not keys sent to a menu.
- Agents without readable conversation files (Codex, Antigravity) keep the terminal.

## Dependências / riscos / perguntas em aberto
- Depends on 002 and 007.
- An approval must show exactly what will run, and expire when the request changes.
