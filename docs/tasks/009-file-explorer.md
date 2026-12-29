---
id: 009
title: File explorer
status: por-detalhar
priority: média
type: feature
area: Web
created: 2026-12-29
updated: 2026-12-29
---

## Objectivo
Browse and read the files and the changes of a project from the hub.

## Porquê
Requested by the user, to follow the work from anywhere.

## Âmbito
- Read-only at first, with a diff of the uncommitted changes.
- Limited to the project folder and its isolated copies. Resolve links and junctions before checking the path.
- Never show `.env`, keys, `.git` or ignored files. Limit the file size.

## Dependências / riscos / perguntas em aberto
- Depends on 007.
- Whether editing is needed: ask the user.
