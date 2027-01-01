---
id: 015
title: Runner on macOS and Linux
status: pronta
priority: alta
type: feature
area: Runner
created: 2026-12-30
updated: 2026-12-30
---

## Progress (2027-01-01)
- Done: steps 1 to 5 of the approach. GitHub Actions passed on the three systems, with a fake agent. Its macOS machines are sometimes not available; the run must then be repeated.
- Found by GitHub Actions: a task could stay in "Doing" after the agent finished, when its turn was shorter than the interval between checks. Corrected.
- Tested on Ubuntu (WSL 2): all the tests in a container, and the install script with systemd.
- Left: the installer test on Windows; the real Claude Code on Linux and on the Mac; publishing the packages (013).

## Objectivo
The runner works on Windows, on Linux and on Macs with Apple Silicon, with the same features.

## Porquê
Requirement of the user, who works on the three systems. Today the runner is built only for Windows (`net10.0-windows`).

## Âmbito
- Inclui: Linux x64 and arm64, with or without a screen; macOS arm64; install script; tests of the three systems in GitHub Actions; the system of each PC shown in the hub.
- Não inclui: Macs with Intel; graphical installers (`.pkg`, `.deb`); Windows on ARM. The Windows installer stays as it is.

## Onde mexer
Only these parts depend on Windows (`server/Orchestrator.Runner/`):

| Part | Today | macOS and Linux |
|---|---|---|
| `Terminal/PseudoTerminal.cs` | ConPTY and job object | Unix pseudo-terminal, process in its own session |
| `Hosting/DetachedProcess.cs` | `CreateProcess` outside the job | New session, without inherited files |
| `Hosting/ProcessLock.cs` | Windows refuses to open a file in use | `flock`. The sharing modes of .NET are not equivalent: the current `IsHeld` would always answer "free" |
| `Hosting/HostProgram.cs` | Windows refuses to delete a program in use | Explicit check of the running sessions, or the copy of a running agent would be deleted |
| `Terminal/CommandLine.cs` | One command line, `.exe` and `.cmd` | List of arguments, files with execute permission, no 32 767 limit |
| `RunnerOptions.cs` (`PairingStore`) | DPAPI | File readable only by the user (mode 600), as SSH does with its keys |
| `Setup/Autostart.cs` | Scheduled task | systemd user service; launchd agent |

- `Orchestrator.Runner.csproj` and `Orchestrator.Tests.csproj`: `net10.0`, without `-windows`.
- Comparisons of paths that ignore case (`SessionManager.SameFolder`, `LocalData`): on Linux they must not.
- `server/Orchestrator.Tests/`: the fake agent is `cmd.exe`; a second one is needed for `sh`.
- New: `deploy/runner/install.sh`, `.github/workflows/`.

## Abordagem sugerida
1. **GitHub Actions first**, with the current Windows tests, so that every later step is checked on the three systems.
2. **Separate the system parts** behind one interface per part, with the Windows code unchanged. The Windows tests must still pass.
3. **Linux.** Do not call `fork` from .NET, which is not safe with several threads: use `posix_openpt` and `posix_spawn`, or a small step of the runner itself that creates the session and then calls `execve`. Prove first that Ctrl+C, resizing and full-screen programs work.
4. **macOS**, with the same code and the differences found by the tests.
5. **Install script:** downloads the release of the system, checks its SHA-256, installs in the folder of the user without `sudo`, asks for the hub address and the code, and turns the automatic start on. The same script updates and uninstalls, and keeps the data. It needs published releases (013); until then it installs from the source.
6. **Real test** with Claude Code: one short session on Linux and one on the Mac, with the user.

## Critérios de aceitação
- [x] The tests pass on Windows, Linux and macOS in GitHub Actions.
- [ ] (Windows and Linux done) On the three systems, an agent keeps running when the runner stops, and the runner finds it again.
- [ ] (Windows and Linux done) Stopping a session also ends what the agent started.
- [ ] The runner starts by itself after the login; on a Linux without a screen, after the machine starts.
- [ ] Update and uninstall do not touch the projects or the local data.
- [ ] The current Windows installation keeps its sessions and its connection after the update.

## Como verificar
- `dotnet test server/Orchestrator.Tests` on the three systems.
- Linux can also be tested on the Windows PC with WSL.

## Dependências / riscos / perguntas em aberto
- **Decided on 2026-12-30:** Linux and Mac with Apple Silicon; tests in GitHub Actions; install script instead of graphical installers.
- **Weaker than on Windows:** a process that leaves the session of the agent on purpose may survive a stop. If the host is killed by force, the agent ends because its terminal closes, not by a guarantee of the system.
- systemd and launchd do not read the profile of the shell: the `PATH` with the agents must be saved at installation.
- On Linux without a screen, starting before the login needs `loginctl enable-linger`, which may ask for the administrator password.
- On macOS the login of Claude Code may be in the Keychain, and macOS asks for permission to read folders such as Documents. Check both in the real test.
- A PC with Windows and WSL would be two PCs for the hub.
- Everything in GitHub Actions is public: only the fake agent and test data.
