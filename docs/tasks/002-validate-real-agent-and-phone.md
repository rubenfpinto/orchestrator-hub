---
id: 002
title: Validate with a real agent and a real phone
status: bloqueada
priority: alta
type: feature
area: Runner
created: 2026-12-29
updated: 2026-12-29
---

## Objectivo
A task is started, followed and answered from a phone, with Claude Code running on a PC.

## Porquê
The chat, permissions, questions, plans, stop, resume and one task through the whole board were tested with the real Claude Code on one PC. The phone, the push service, a second PC and a real agent in an isolated copy were not.

## Âmbito
- Inclui: one real session per flow, corrections of what fails.
- Não inclui: new features.

## Onde mexer
- `server/Orchestrator.Runner/Sessions/` (`SessionManager`, `ActivityHook`, `LiveTerminal`).
- `web/src/pages/Session.tsx`, `web/src/chat.tsx`, `web/src/push.ts`, `web/public/sw.js`.

## Abordagem sugerida
1. Install the runner on a second PC with the installer, sign out and in again, and confirm that it reconnects. Pair it and start a free session with a low-cost model.
2. Answer a permission request and a question from the phone, in the chat.
3. Start a task in an isolated copy and check that the agent commits on its own branch without asking, and does not merge. Create a conflict and use "Integrate with agent".
4. Install the PWA on the phone (on iPhone, from Add to Home Screen; the browser built into the Claude application cannot register `sw.js`, so use a normal browser), turn notifications on and tap a notification with the application closed and open.
5. Measure the hook: `Orchestrator.Runner.exe hook` took 225 to 700 ms and runs after every tool call. If it slows the agent, use an asynchronous hook or a smaller executable.

## Critérios de aceitação
- [ ] A permission can be approved from the phone.
- [ ] The three notification types arrive with the phone locked and open the right session.

## Como verificar
- Manual test with the user, one flow at a time.
- `dotnet test server/Orchestrator.Tests` still passes.

## Dependências / riscos / perguntas em aberto
- **Blocked:** depends on 001 for the phone.
- Real sessions use the subscription of the user: ask which project to use before starting one.
