---
id: 013
title: Release process with installers
status: por-detalhar
priority: média
type: feature
area: Deploy
created: 2026-12-29
updated: 2026-12-29
---

## Objectivo
Every project is released in the same way, with an installer and documentation.

## Porquê
Explicit requirement of the user.

## Âmbito
- A fixed script per project type (web, desktop, Android, ...): tests, version, build, installer, checksum, release notes, installation guide.
- A `/release` skill starts the script. The agent only acts when a step fails and never improvises the steps.
- The hub shows the releases and asks for approval before publishing.
- Start with this repository (`deploy/runner/` and 001), then turn it into a template.

## Dependências / riscos / perguntas em aberto
- Depends on 001. The runner already has its script and installer (`deploy/runner/`).
- Project types and publishing destinations: ask the user.
- Script templates in the project repositories are project facts and are allowed there; agent instructions are not.
