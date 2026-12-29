---
id: 003
title: Keep the agents alive when the runner restarts
status: pronta
priority: alta
type: refactor
area: Runner
created: 2026-12-29
updated: 2026-12-29
---

## Objectivo
Stopping, updating or restarting the runner does not stop the running agents.

## Porquê
Today the terminals live inside the runner, in a job object that ends them with it. Every update would interrupt the work and make the agents read their context again.

## Âmbito
- Inclui: a host process per session, reconnection after a restart, and stopping a session from the hub.
- Não inclui: automatic updates (004); surviving a Windows restart.

## Onde mexer
- `server/Orchestrator.Runner/Terminal/PseudoTerminal.cs` (ConPTY and job object).
- `server/Orchestrator.Runner/Sessions/LiveTerminal.cs` (buffer, numbering, log).
- `server/Orchestrator.Runner/Sessions/SessionManager.cs` (`Load` marks running sessions as interrupted).
- `server/Orchestrator.Runner/Program.cs` (commands `hook` and `pair`; add `host`).

## Abordagem sugerida
1. Move `PseudoTerminal` and `LiveTerminal` to a process started as `Orchestrator.Runner host <session folder>`, outside the job object of the runner.
2. Talk to it through a named pipe restricted to the current Windows user: attach, detach, input, resize, kill, output and exit.
3. Keep the job object inside the host, so that the agent and its children still end together.
4. The host writes the exit code to the session folder, so that a session that ended while the runner was off is reported correctly.
5. On start, the runner reconnects to the hosts that are still alive and marks the others as interrupted.
6. Run the host from a copy of the program folder, or a running agent will lock the files and block updates.

## Critérios de aceitação
- [ ] With an agent running, the runner is ended and started again: the session is still running and the terminal shows everything written meanwhile.
- [ ] Stopping a session leaves no processes behind.
- [ ] If the host is ended by force, the session appears as interrupted.

## Como verificar
- New end-to-end test that restarts the runner in the middle of a session, in `EndToEndTests.cs`.
- `dotnet test server/Orchestrator.Tests`.

## Dependências / riscos / perguntas em aberto
- Interactive sessions must stay in a real terminal; do not replace them with `claude -p`.
