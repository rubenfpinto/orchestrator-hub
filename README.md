# Orchestrator

Orchestrator is a local web application for managing development projects and launching AI coding agents (command-line tools such as Claude Code, Codex and Antigravity) on their tasks.

For each registered project it shows the project context, the roadmap and the pending tasks, all read from the project repository. Each task can be assigned an agent, an account profile, a model and an effort level. The agent is then started in a real terminal, either inside the browser or in an external console window, and its session can be resumed later.

The instructions given to the agents (rules, working modes and the task template) are kept in the Orchestrator rather than in the project repositories. The repositories therefore contain only project material: `README.md`, `CONTEXT.md`, `ROADMAP.md` and one file per pending task.

## Features

- Project list with context, roadmap and paginated task list, read from each repository (`docs/` or the repository root).
- Per-task assignment of agent, profile, model, effort and launch location, remembered for the next launch.
- Terminal in the browser (based on `node-pty` and xterm.js), which survives closing the browser, or an external console window, which survives the server.
- Session resume, terminal logs and token usage per session (Claude Code).
- Several accounts per agent through profiles, each with its own login folder.
- Several agents per project, either in the main repository or in isolated copies (`git worktree`), with merge or agent-assisted integration.
- Session states from Claude Code hooks: working, needs attention, waiting.
- "Detail" mode, which turns a rough task into a task ready for execution, and "Organise" mode, which brings a repository into the expected document format.
- Interface in English and Portuguese, selected in the sidebar.

## Requirements

- Windows 10 or 11.
- Node.js 24 or later.
- At least one supported agent installed and available in `PATH` (`claude`, `codex` or `agy`).
- Git, for the isolated copies and the repository status.

## Installation

```
git clone <repository URL>
cd Orchestrator
npm install
```

## Running

- Double-click `iniciar.cmd`, which starts the server and opens the browser, or
- run `npm start` and open `http://127.0.0.1:4317/`.

On the first start, the local data files listed below are created from `examples/`. Existing files are never overwritten.

## Local data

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

## Security

The server listens only on `127.0.0.1`. Because it starts processes with the permissions of the current user, it rejects requests with an unexpected `Host` header (protection against DNS rebinding) and accepts state changes and terminal connections only from its own page (`Origin` check).

## Online platform (in development)

The `server/` and `web/` folders contain the next version: a hub in .NET 10 with a React PWA, which controls the projects of several PCs from any browser or phone, and a runner that is installed on each PC. The agents and their logins stay on the PCs. See [docs/CONTEXT.md](docs/CONTEXT.md#online-platform).

## Development

- Type check: `npm run check`
- Tests: `npm test`

The code runs directly on Node.js 24 (type stripping), without a build step. Technical details are given in [docs/CONTEXT.md](docs/CONTEXT.md), and planned work in [docs/ROADMAP.md](docs/ROADMAP.md).

## Licence

[MIT](LICENSE)
