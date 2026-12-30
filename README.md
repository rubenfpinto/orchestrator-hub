# Orchestrator

Orchestrator manages development projects and launches AI coding agents (command-line tools such as Claude Code, Codex and Antigravity) on their tasks. The agents run on your own PCs, with your own accounts.

For each registered project it shows the project context, the roadmap and the pending tasks, all read from the project repository. The instructions given to the agents (rules, working modes, roles and the task template) are kept in the Orchestrator rather than in the project repositories.

The repository contains two applications:

| | Folders | State |
|---|---|---|
| **Online platform** | `server/`, `web/`, `deploy/` | In development. Runner for Windows, Linux and macOS (Apple Silicon); see the limits below. |
| **Version 1** | `src/`, `public/` | Complete, for one PC. It will be removed when the platform replaces it. |

## Online platform

```
Browser / phone (PWA) --> Hub (one) <-- outbound connection -- Runner (one per PC) --> agents, repositories, logins
```

The hub (.NET 10) serves the interface (React) and relays between the browser and the PCs. The runner (.NET 10) is installed on each PC and starts the agents. Code, credentials and conversations are not stored in the hub.

- Account with two-factor login, and pairing of each PC with a one-time code.
- Task board with one branch per task, review by an agent and completion with a merge. The platform never pushes.
- Conversation with each agent; permission requests and questions are answered in the hub. The terminal is always available.
- Roles (developer, reviewer, architect, ...) with their own instructions, model and tools.
- Manager per project, which proposes a plan and starts the agents only after it is approved.
- Limits per PC, project and account, with a queue. Token usage per project, role and day (Claude Code).
- Changes and files of each project, read-only.
- Interface in English and Portuguese.

### Current limits

- Tested with real agents only with Claude Code, on one Windows PC. On Linux the runner was tested with a fake agent; on macOS it was not tested yet. The manager works only with Claude Code.
- Not yet tested: notifications on a real phone, and several PCs.
- The hub listens on `127.0.0.1` and needs an HTTPS proxy to be used from other devices. **Do not expose it to the internet:** whoever controls the hub can start agents on the paired PCs.

### Try it on one PC

Requirements: Windows 10 (1809) or 11 (for Linux and macOS see [deploy/runner/README.md](deploy/runner/README.md)), .NET 10 SDK, Node.js 24, Git and at least one supported agent installed.

```
git clone https://github.com/rubenfpinto/orchestrator-hub.git
cd orchestrator-hub/web
npm install
npm run build
cd ..
dotnet run --project server/Orchestrator.Hub
```

Open `http://127.0.0.1:4320` and create the account with the setup code written in the console. Choose **Add PC** and, in another console, use the code it shows:

```
dotnet run --project server/Orchestrator.Runner -- setup <full path of a folder for the local data>
dotnet run --project server/Orchestrator.Runner -- pair http://127.0.0.1:4320 <code>
dotnet run --project server/Orchestrator.Runner
```

To use it from other PCs and from the phone, install the hub on a Linux machine with Docker ([deploy/hub/README.md](deploy/hub/README.md)) and the runner on each PC ([deploy/runner/README.md](deploy/runner/README.md)). The architecture is in [docs/CONTEXT.md](docs/CONTEXT.md#online-platform) and the planned work in [docs/ROADMAP.md](docs/ROADMAP.md).

## Version 1

A local web application for a single PC. Each task is assigned an agent, an account profile, a model and an effort level, and the agent is started in a real terminal, in the browser or in an external window.

### Features

- Project list with context, roadmap and paginated task list, read from each repository (`docs/` or the repository root).
- Per-task assignment of agent, profile, model, effort and launch location, remembered for the next launch.
- Terminal in the browser (based on `node-pty` and xterm.js), which survives closing the browser, or an external console window, which survives the server.
- Session resume, terminal logs and token usage per session (Claude Code).
- Several accounts per agent through profiles, each with its own login folder.
- Several agents per project, either in the main repository or in isolated copies (`git worktree`), with merge or agent-assisted integration.
- Session states from Claude Code hooks: working, needs attention, waiting.
- "Detail" mode, which turns a rough task into a task ready for execution, and "Organise" mode, which brings a repository into the expected document format.
- Interface in English and Portuguese, selected in the sidebar.

### Requirements

- Windows 10 or 11.
- Node.js 24 or later.
- At least one supported agent installed and available in `PATH` (`claude`, `codex` or `agy`).
- Git, for the isolated copies and the repository status.

### Installation

```
git clone https://github.com/rubenfpinto/orchestrator-hub.git
cd orchestrator-hub
npm install
```

### Running

- Double-click `iniciar.cmd`, which starts the server and opens the browser, or
- run `npm start` and open `http://127.0.0.1:4317/`.

On the first start, the local data files listed below are created from `examples/`. Existing files are never overwritten.

### Local data

The following files and folders are personal data. They live in the Orchestrator folder, are excluded from git and must never be committed:

| Path | Content |
|---|---|
| `settings.json` | Port, projects folder (`devRoot`), default launch mode, document folders, tasks per page, interface language |
| `agents.json` | Agents, their command-line options and the account profiles |
| `global/` | Instructions sent to the agents: `core.md` and the files in `modes/` |
| `projects/<name>/` | One folder per registered project: `project.json` and, optionally, `rules.md`, `mcp.json`, `settings.json` |
| `perfis/` | Login folders of the agent profiles (credentials) |
| `.state/` | Runtime state: sessions, terminal logs, assignments |

When `devRoot` is not set, the folder that contains the Orchestrator is used as the projects folder.

### Security

The server listens only on `127.0.0.1`. Because it starts processes with the permissions of the current user, it rejects requests with an unexpected `Host` header (protection against DNS rebinding) and accepts state changes and terminal connections only from its own page (`Origin` check).

## Development

- Platform: `dotnet test server/Orchestrator.Tests` (Windows, Linux and macOS; uses a fake agent). GitHub Actions runs it on the three systems.
- Version 1: `npm run check` (types) and `npm test`. The code runs directly on Node.js 24, without a build step.

## Licence

[MIT](LICENSE)
