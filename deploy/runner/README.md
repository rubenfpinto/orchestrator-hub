# Runner installer

Connects a PC to the hub. Everything is installed for the current user, without administrator rights.

- [Windows](#windows): graphical installer.
- [Linux and macOS](#linux-and-macos): install script.

## Linux and macOS

Linux on x64 or ARM64, with systemd; macOS on Apple Silicon. **On both, tested only with a fake agent so far, not with the real Claude Code.**

Before installing: sign in with the user that has the logins of the agents, and open one agent in this terminal to confirm that it is found. The `PATH` of this moment is saved for the runner; after installing an agent in a new folder, run the script again.

1. In the hub, choose **Add PC**. It shows the hub address and a code.
2. Get the program. There are no published packages yet, so install from the repository, which needs Git and the .NET 10 SDK:

   ```bash
   git clone https://github.com/rubenfpinto/orchestrator-hub.git
   cd orchestrator-hub
   ./deploy/runner/install.sh
   ```

3. Answer the questions: Orchestrator folder, hub address and code. Without questions: `install.sh --data-dir <folder> --hub <address> --code <code>`. The exit code is 10 when the PC could not be configured or connected.

On a Linux without a screen, choose to start with the machine (`--start-at-boot`). It may show one `sudo` command to run.

- **Update:** `git pull` and the script again. It asks nothing and does not interrupt running agents.
- **Uninstall:** `./deploy/runner/install.sh uninstall`. Running agents are stopped. History, logs and the connection are kept, unless `--delete-history` is added. The Orchestrator folder and the projects are always kept.
- **State:** `~/.local/lib/orchestrator-runner/bin/Orchestrator.Runner status`.
- **PC offline:** read `runner.log` in the state folder, and `systemctl --user status orchestrator-runner` (Linux) or `launchctl print gui/$(id -u)/orchestrator-runner` (macOS).

| Path | Content |
|---|---|
| `~/.local/lib/orchestrator-runner` | Program |
| `~/.local/share/Orchestrator/Runner` (Linux), `~/Library/Application Support/Orchestrator/Runner` (macOS) | Settings, log, sessions and `pairing.bin` (connection to the hub, readable only by the user) |

Package with the program included, for PCs without the SDK: `./deploy/runner/build.sh` writes `dist/orchestrator-runner-<version>-<system>.tar.gz`. Extract it and run its `install.sh`.

Test: build two versions (`--version 0.1.0` and `0.1.1`), extract them, set `ORCH_TEST_INSTALLER` and `ORCH_TEST_INSTALLER_UPDATE` to both `install.sh`, and run `dotnet test server/Orchestrator.Tests --filter InstallScriptTests`. It uses its own name and folders.

## Windows

### Before installing

- Windows 10 (1809) or 11, 64-bit. .NET is not needed.
- Sign in to Windows with the user that has the logins of the agents (Claude Code, Codex, ...). The agents must already be installed for that user.
- The hub must be reachable over HTTPS from this PC.

### Install

1. In the hub, choose **Add PC**. It shows the hub address and a code, which works once and expires in a few minutes.
2. Run `OrchestratorRunner-<version>-setup.exe`. The installer is not signed, so Windows SmartScreen may show a warning: compare the file with its `.sha256` (`Get-FileHash <file>`) and choose **More info > Run anyway**.
3. Choose the Orchestrator folder. If the PC already has version 1, choose its folder (the one with `agents.json`). Otherwise keep the suggested one: the files are created from templates. Existing files are never changed.
4. Enter the hub address and the code. The PC appears in the hub at the end.

A PC without version 1 starts with no projects. Add them in the hub, on the page of the PC: **Add project** lists the folders next to the Orchestrator folder. If the projects are elsewhere, set their folder in `settings.json`:

```json
"devRoot": "C:\\Dev"
```

Silent installation: `/VERYSILENT /SUPPRESSMSGBOXES /DATAROOT=<folder> /HUB=<address> /CODE=<code>`. The exit code is 10 when the PC could not be configured or connected.

### Update

Run the installer of the new version. It asks nothing and keeps the connection, the settings and the sessions. Agents that are running are not interrupted.

### Uninstall

In Windows, **Settings > Apps > Orchestrator Runner > Uninstall**. The agents that are running are stopped. The uninstaller asks whether to delete the session history, the logs and the connection to the hub; the Orchestrator folder and the projects are always kept. Then remove the PC in the hub.

### Where things are

| Path | Content |
|---|---|
| `%LOCALAPPDATA%\Programs\Orchestrator Runner` | Program |
| `%LOCALAPPDATA%\Orchestrator\Runner\settings.json` | Settings of this PC, in the format of `appsettings.json` |
| `%LOCALAPPDATA%\Orchestrator\Runner\runner.log` | Log (5 MB, plus the previous one in `runner.old.log`) |
| `%LOCALAPPDATA%\Orchestrator\Runner\sessions` | Sessions and terminal logs |
| `%LOCALAPPDATA%\Orchestrator\Runner\pairing.bin` | Connection to the hub, encrypted for this Windows user |

### Problems

- **The PC appears offline:** read `runner.log`. The scheduled task "Orchestrator Runner" starts the runner at login and checks every 5 minutes that it is running.
- **Stop or start the runner by hand:** `Orchestrator.Runner.exe autostart off` or `autostart on`, in the `bin` folder of the program. Running agents are not affected.
- **The PC was removed from the hub, or the hub has a new address:** run `Orchestrator.Runner.exe pair <address> <code>`, then `autostart off` and `autostart on`.

### Build the installer

Requirements: .NET 10 SDK and Inno Setup 6.4 or later (`winget install JRSoftware.InnoSetup`).

```powershell
powershell -ExecutionPolicy Bypass -File deploy\runner\build.ps1 -Version 0.1.0
```

The result is in `deploy\runner\dist`, which is not in git. Without `-Version`, the version of `Orchestrator.Runner.csproj` is used.

### Test the installer

The test installs, updates and uninstalls a separate copy on this PC, with its own name and folders, and a fake agent. It needs two versions:

```powershell
$id = '-AppName', 'Orchestrator Runner Test', '-AppId', '0D1B8C52-7F0E-4C55-8E53-4C0B6E9C9D11'
powershell -ExecutionPolicy Bypass -File deploy\runner\build.ps1 -Version 0.1.0 @id -OutputDir "$env:TEMP\orch-installer"
powershell -ExecutionPolicy Bypass -File deploy\runner\build.ps1 -Version 0.1.1 @id -OutputDir "$env:TEMP\orch-installer"
$env:ORCH_TEST_INSTALLER = "$env:TEMP\orch-installer\OrchestratorRunner-0.1.0-setup.exe"
$env:ORCH_TEST_INSTALLER_UPDATE = "$env:TEMP\orch-installer\OrchestratorRunner-0.1.1-setup.exe"
dotnet test server\Orchestrator.Tests --filter InstallerTests
```
