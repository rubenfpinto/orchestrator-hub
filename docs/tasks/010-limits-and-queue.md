---
id: 010
title: Agent limits and queue
status: por-detalhar
priority: alta
type: feature
area: Runner
created: 2026-12-29
updated: 2026-12-29
---

## Objectivo
Never have more agents running than the limits per project, per PC and per account.

## Porquê
Main tool to control the usage. Today there is no limit at all.

## Âmbito
- The check is made by code, never by an agent. The runner enforces project and PC limits; the hub enforces the account limit, because two PCs may use the same subscription.
- What exceeds the limit waits in a queue with priority, visible and cancellable.
- Agents waiting for the user count or not: decide with the user.
- Show usage per day, project and role.

## Dependências / riscos / perguntas em aberto
- Depends on token usage (006).
- Identify an account across PCs without sending the e-mail address or the credentials to the hub, for example with a hash.
- Default values: ask the user.
