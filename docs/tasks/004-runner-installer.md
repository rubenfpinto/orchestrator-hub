---
id: 004
title: Installer and automatic start of the runner
status: pronta
priority: alta
type: feature
area: Runner
created: 2026-12-29
updated: 2026-12-29
---

## Objectivo
Adding a PC takes one installer, the hub address and a pairing code.

## Porquê
Several PCs will be added. The user wants every deploy to be done in the same way, with installers and documentation.

## Âmbito
- Inclui: installer, pairing during installation, choice of the Orchestrator folder, start at Windows login, update, uninstall, guide.
- Não inclui: installing the AI agents and their logins; the general release process (013), which reuses this one.

## Onde mexer
- `server/Orchestrator.Runner/Program.cs`, `RunnerOptions.cs`, `appsettings.json` (`Runner:DataRoot`).
- New folder `deploy/runner/`.

## Abordagem sugerida
1. Publish self-contained for `win-x64`, so that the PC does not need .NET.
2. Start through a scheduled task at login of the current user, hidden and restarted on failure. **Not as a Windows service**: a service does not see the agent logins of the user.
3. Keep the settings of the PC outside the program folder, so that updates do not replace them; today `DataRoot` is only read from `appsettings.json`, the environment or the command line.
4. Write logs to a file with a size limit; today they only go to the console.
5. Decide with the user between Inno Setup, Velopack and a PowerShell script.

## Critérios de aceitação
- [ ] On a clean PC the runner is connected at the end of the installation.
- [ ] It reconnects after a Windows login.
- [ ] An update keeps the pairing and the sessions.
- [ ] Uninstalling removes the scheduled task and the program and asks before deleting the sessions.

## Como verificar
- Install, update and uninstall on a second PC or in Windows Sandbox.

## Dependências / riscos / perguntas em aberto
- An update does not stop the agents: each session runs in its own host process, from a copy of the program in the state folder. Confirm that this also holds when the runner is started by the scheduled task, whose job object may not let the hosts leave (`DetachedProcess`).
- Uninstalling must stop the running hosts first.
- An unsigned installer triggers a SmartScreen warning.
- A new PC also needs the local data of the Orchestrator (`agents.json`, `global/`, `projects/`), today created by version 1 from `examples/`. The installer must create it.
