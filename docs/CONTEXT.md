# Orchestrator — project context

Updated: 2026-12-29

## Purpose

Orchestrator is a **local** web application (it listens only on `127.0.0.1`) for managing the development projects in a projects folder and launching command-line AI agents on them.

For each project it shows the context, the roadmap and the pending tasks. For each task the user chooses the **agent, profile (account), model and effort**. "Start" launches the agent in a real terminal, which the user operates from the browser or from an external console window.

The Orchestrator keeps the **instructions for agents**, so that they are not repeated in every project. These instructions are sent to the agent when it starts.

All data is kept in **files**; there is no database. The application uses the files that already exist in a repository and adds only those that are missing.

This document describes version 1, which is in use. The online platform that will replace it is described in the next section.

## Online platform

Under development in `server/` and `web/`; the plan is in [ROADMAP.md](ROADMAP.md#online-platform).

```
Browser / phone (PWA) ──► Hub (one, online) ◄── outbound connection ── Runner (one per PC) ──► agents, repositories, logins
```

- **`server/Orchestrator.Hub`** (ASP.NET Core 10, SignalR, SQLite through EF Core): login, teams, push notifications, audit log and relay between browsers and PCs. It also serves the compiled interface. It stores no code, credentials or terminal output; project documents and terminal output only pass through it.
- **`server/Orchestrator.Runner`** (.NET 10, Windows): starts the agents in pseudo-terminals (ConPTY) and keeps the sessions. It reads the same local data as version 1 (`settings.json`, `agents.json`, `global/`, `projects/`) and never writes to it. Its own state is in `%LOCALAPPDATA%/Orchestrator/Runner`.
- **`server/Orchestrator.Contracts`**: messages between both. `IRunnerClient` is the complete list of commands a PC accepts.
- **`server/Orchestrator.Tests`**: unit, security and end-to-end tests with a real hub, runner and terminal, and a fake agent.
- **`web/`** (React, TypeScript, Vite): the PWA. `npm run build` writes to `server/Orchestrator.Hub/wwwroot`, which is not in git.

How it works:
- The runner opens the connection, so no port is opened on the PC and it works behind NAT and CGNAT. If the connection drops, the agents keep working.
- Terminal output is sent only while somebody is viewing it. Each chunk is numbered; when one is missing the browser asks for the whole content again.
- Each session has its own host process (`Orchestrator.Runner host <session folder>`, code in `Hosting/`), which owns the terminal. Stopping, updating or killing the runner does not stop the agents; on start it reconnects to the hosts through a named pipe restricted to the Windows user.
- The agent and its children are in a job object of the host: they end together. The host holds `host.lock` open while it lives and writes `exit.json` at the end. A session without either is shown as interrupted, for example after a Windows restart, and can be resumed.
- Hosts and hooks run from a copy of the program in `program/<version>` in the state folder, so that running agents do not lock the files of the runner. Unused copies are removed.
- The settings of each PC are in `settings.json` in the state folder, outside the program folder. They override `appsettings.json`; environment variables and the command line override both.
- The installed runner is started by a scheduled task of the user (`Setup/Autostart.cs`), at login and again within 5 minutes if it stops. It is not a Windows service, because a service does not see the agent logins.
- A new runner talks to older hosts: in the pipe messages (`HostMessage`), fields and types may only be added.
- Session states come from the hooks of Claude Code, which run `Orchestrator.Runner hook <session folder>`. They use no tokens.
- SQLite was chosen because there is one user and one hub process, and it needs no separate server. Access goes through EF Core.

Security (whoever enters the hub can run code on every PC):
- One account, created with a code shown in the hub console, always with a second factor. Lockout after 5 failures and a rate limit per address.
- State changes and the real-time connection are accepted only from the page itself (`Origin` check).
- Pairing codes work once and expire. The hub stores only the hash of the runner token; on the PC it is encrypted for the Windows account (DPAPI). Removing a team closes its connection immediately.
- The runner accepts only project, task and agent names that exist in its own configuration, never paths.
- The hub listens on `127.0.0.1` and needs an HTTPS proxy in front of it. Forwarded headers are accepted only from the same machine.
- The `data/` folder of the hub contains the database and the signing keys, and must be protected and backed up.

Build, run and test:
- Requirements: .NET 10 SDK, Node.js 24, and Windows for the runner and the tests.
- Interface: `npm install` and `npm run build` in `web/` (before building the hub). Development: `npm run dev`, with the hub running.
- Hub: `dotnet run --project server/Orchestrator.Hub`, then open `http://localhost:4320`.
- Runner on a PC: the installer; see [deploy/runner/README.md](../deploy/runner/README.md), which also covers building and testing it.
- Runner in development: `Orchestrator.Runner setup <Orchestrator folder>` and `Orchestrator.Runner pair <hub address> <code>` once; then start it without arguments, in the session of the Windows user that has the agent logins.
- Tests: `dotnet test server/Orchestrator.Tests`.
- New migration: `dotnet tool restore` in `server/`, then `dotnet ef migrations add <Name> -o Data/Migrations` in `server/Orchestrator.Hub`.

Where to add things:
- **New command for the PCs:** `IRunnerClient` in the contracts, its handler in `HubLink.Register`, a route in `TeamEndpoints`, a function in `web/src/api.ts`. Expected errors use a code from `ErrorCodes`, translated in `web/src/i18n.ts`.
- **New notification:** `Notifications.For` in `server/Orchestrator.Hub/Push`.
- **Interface texts:** written where they are used, in both languages, with `tr('English', 'Português')`.

Known limitations of the platform:
- There is no limit on the number of agents.
- The hub keeps the projects and sessions of a PC in memory only: after the hub restarts, a PC that is off appears without them until it connects.
- The size of the terminal is shared: with two devices on the same session, the last one to resize it decides.
- The hook starts a .NET process after every tool call of the agent (225 to 700 ms measured).
- The interface has no automated tests in the repository; it was checked in a real browser, at PC and phone width.

## Core principle: what stays in the repository and what stays in the Orchestrator

The repository holds **what the project is and what remains to be done**. The Orchestrator holds **how agents are expected to work**.

Repositories may be shared with other developers, so they must not contain personal preferences or traces of AI tools.

**Criterion for each rule or file:** would the rule still be true for another developer opening the project?
- **Yes**: it is a project fact and belongs in the repository `CONTEXT.md`, in a conventions section. Examples: "do not commit directly to `main`", "tests run with `dotnet test X.Tests`".
- **No**: it is an instruction for agents and belongs in the Orchestrator. Examples: "always run the tests before finishing", "do not deploy, only prepare the publish output".

### The repository contains ONLY

```
<Repository>/
  README.md        ← together with any existing user guides
  docs/
    CONTEXT.md     ← purpose, stack, architecture, how to build, run, test and deploy, conventions
    ROADMAP.md
    tasks/
      012-short-title.md   ← PENDING tasks only
```

- There is no `.orchestrator/` folder in the repository. The Orchestrator relies only on this naming convention, so the repository shows ordinary documentation without traces of the tool.
- `CONTEXT.md` must state **how to build, run and test**. Without it, a newly launched agent cannot confirm that its work functions.
- **Completed tasks are deleted.** The agent deletes the task file when the task is complete, without committing. The deletion stays with the code changes and goes into the same commit, so the git history records which commit resolved the task. No history of completed tasks is kept.
- **Tasks in the repository contain no execution data** (agent, profile, model, effort, session ID, logs). That data changes constantly and would add noise to the commits, so it is kept in the Orchestrator.

### Moved out of repositories into the Orchestrator

Every instruction for agents or personal preference: `CLAUDE.md`, `.claude/`, `.cursor/`, `.grok/`, `.agents/`, `.agentsroom/`, `.mcp.json`, session notes, handoff files, etc. Execution data (assignments, sessions and logs) is also kept in the Orchestrator.

## Documents folder

`CONTEXT.md`, `ROADMAP.md` and `tasks/` are normally kept in `docs/`; `README.md` stays at the root. The root remains supported for repositories that already keep the documents there.

- **Lookup order:** the `docsDir` of `project.json`, if set (`""` = root). Otherwise, the first entry of `docsDirs` in `settings.json` that already contains `CONTEXT.md`, `ROADMAP.md` or `tasks/`. Otherwise, the first entry of `docsDirs` (`docs`).
- The lookup is repeated on every request and is not stored, so the documents are still found after they are moved.
- **Agents are informed:** the instructions include a "Documents of this repository" section with the folder, and the first message uses the correct path (for example `docs/tasks/001-x.md`).
- **In Organise mode** the target is always the standard folder (`docsDir` or the first entry of `docsDirs`). If the documents are currently elsewhere, the agent proposes moving them with `git mv`.

## Commits

The rules are in `global/core.md` and apply to every agent:

- **Agents do not commit on their own.** The user commits, or requests a commit explicitly; each request applies only to that commit.
- **Commit messages contain no `Co-Authored-By` line or other reference to AI tools.** For Claude Code this is also enforced through the session settings (`attribution`). For other agents it depends on the rule.
- **At the end of each task the agent asks whether a short summary of the work is wanted, and does nothing else.** The summary is written in English.
- Commit messages are written in English.
- "Integrate with agent" is the only exception: pressing that button is the request for that merge.

## Structure of the Orchestrator

```
Orchestrator/
  src/                       ← server, sessions, launcher (TypeScript)
  public/                    ← user interface (plain JavaScript)
  test/                      ← unit and integration tests
  examples/                  ← templates for the local data below
  docs/                      ← this documentation
  --- local data, excluded from git ---
  settings.json
  agents.json                ← agents and profiles: how to launch each CLI, model/effort options, login folder
  global/
    core.md                  ← sent ALWAYS (language, document dates, code and git rules, ...)
    stacks/                  ← OPTIONAL categories, for example dotnet.md, python.md
    topics/                  ← OPTIONAL categories, for example docs.md, deploy.md
    modes/
      detail.md              ← instructions of the "Detail" mode
      organize.md            ← instructions of the "Organise" mode
      task-template.md       ← task template, sent in every session
  projects/
    <Project>/
      project.json           ← repository path, default categories, default agent and profile
      rules.md               ← OPTIONAL: instructions for this project only
  perfis/                    ← login folders of the profiles (credentials)
  .state/                    ← assignments, sessions, logs
```

On start-up, `src/main.ts` creates `settings.json`, `agents.json`, `global/` and `projects/` from `examples/` when they are missing. Existing files are never overwritten.

### Instruction categories

Stacks differ widely (for example ASP.NET Core, Python, Kotlin/Android, Arduino). A single file would send rules about one stack to an agent working on another, which consumes context and misleads the model. Instructions can therefore be split into categories under `global/stacks/` and `global/topics/`.

- Each project declares its default categories in `project.json`, for example `["stacks/dotnet", "topics/deploy"]`.
- When launching a task, categories can be switched on and off with checkboxes. The selector appears only when category files exist.

### Per-project rules.md

Kept in the Orchestrator. Most rules are global and live in `global/`. A project `rules.md` is created only when an instruction specific to that project appears. Examples:
- "Do not run migrations or touch the database in this project."
- "Do not deploy; only prepare the publish output."

## Agents and profiles (several accounts)

Supported agents: **Claude Code, Codex and Antigravity** (the `agy` command).

An agent may have several accounts. Each CLI stores its login in a configuration folder, and the application points to that folder through an environment variable when it starts the process:

| Agent | Account separation |
|---|---|
| Claude Code | `CLAUDE_CONFIG_DIR=...\perfis\claude-<profile>` |
| Codex | `CODEX_HOME=...\perfis\codex-<profile>` |
| Antigravity | Not supported: the login is stored in the Windows credential store (`gemini:antigravity`), and changing the user folder does not separate it. Only the default profile exists. |

In `agents.json` each account is a **profile**. When assigning a task, the user chooses the profile, the model and the effort. Login takes place once per profile, in a terminal opened by the application.

## Tasks

Tasks must be **highly detailed**, so that a newly launched agent can carry them out without further investigation. The template is `global/modes/task-template.md`. The headings and the field values are in Portuguese, because the project documents are written in pt-PT and the application reads the `status` values.

### States and the "Detail" action

| `status` | Meaning |
|---|---|
| `por-detalhar` | Only an idea. It **cannot be assigned for execution**. A missing `status` counts as `por-detalhar`. |
| `pronta` | Ready to be executed. |
| `bloqueada` | Detailed, but depends on something else (another task, a decision, a resource). The application shows a warning but allows launching it. |

- For `por-detalhar` tasks, the task page shows **"Detail"** instead of "Start task". It launches an agent with `global/modes/detail.md` and the template. That agent explores the code without changing it, rewrites the task in the template, asks about decisions that belong to the user and, once approved, changes `status` to `pronta`. It does not commit without a request.
- One file per task, rather than a single large `TODO.md`: the application can keep the state of each task, and the agent can update or delete its own.

## Launch flow ("Start")

1. The application assembles what is sent:
   - **Instructions (system prompt):** `global/core.md` + the "Documents of this repository" section + selected categories + `projects/<X>/rules.md` (if present) + mode instructions + task template. Claude Code receives them through `--append-system-prompt`, so that they do not occupy the conversation and are treated as rules rather than as a request. For agents without that option (Codex, Antigravity), or when they exceed 20 000 characters, they are written to `.state/sessions/<id>/instrucoes.md` and the first message asks the agent to read them.
   - **First message:** asks the agent to read `CONTEXT.md` and the task file. **The content is not pasted**: on Windows the whole command line must fit in 32 767 characters, and `CONTEXT.md` plus a detailed task easily reach 25 000.
2. The user chooses **where to open** each launch:
   - **Terminal in the browser:** a real pseudo-terminal (ConPTY, through `node-pty`) shown with xterm.js. Closing the browser does not stop the agent; stopping the server does (the session can be resumed).
   - **External window:** a Windows console (`start`). It survives the server, but its output does not pass through the application.
3. In both modes the agent is started by `src/launcher.ts`: it cleans the environment (see `envRemove`), applies the profile folder, starts the CLI in the repository and writes `exit.json` at the end.
4. The agent session ID is stored in `.state/` (never in the repository). For Claude Code the application chooses it (`--session-id`), so "Resume" runs `claude --resume <id>`, in the browser or outside.

Configuration that some repositories keep in `.mcp.json` and `.claude/settings.json` moves out of the repository: if `projects/<X>/mcp.json` or `projects/<X>/settings.json` exists, the application passes it to Claude Code (`--mcp-config`, `--settings`).

## Several agents in the same project

- By default every agent runs in the **main repository**, on its current branch. Agents see each other's changes.
- An agent that starts while another is already running receives a warning in its first message: do not touch the other agent's work, re-read files before editing them, stage only its own files when a commit is requested (no `git add -A`), and do not use `checkout`, `reset` or `stash` or switch branches.
- The form shows the branch and which sessions share the folder; the session list shows "main repository · <branch>".
- **Optional isolated copy:** the agent works in a `git worktree` under `<devRoot>/.worktrees/<Project>/<task>`, on a new branch `orch/<task>` created from the current branch. The first message states that it must not commit, merge or push without a request, and that integration includes only what is committed on that branch.
- For isolated copies, "Integrate…" shows the commits and changed files and offers "Direct merge" (`git merge --no-ff`; on conflicts the merge is aborted and nothing changes) or "Integrate with agent" (an agent in the main repository performs the merge, resolves conflicts and runs the verification from `CONTEXT.md`). "Delete copy" then removes the folder and the branch.
- The direct merge is refused if the main repository has uncommitted changes or is on another branch. A copy whose agent is still running cannot be integrated.

## Session states

Claude Code receives, through the session `--settings`, hooks that run `src/hook.ts` and write `activity.json` to the session folder. The server reads that file every 2 seconds:

| Claude Code event | State in the application |
|---|---|
| `UserPromptSubmit`, `PostToolUse` | working |
| `Notification` (permission, question) | **needs attention** (the message is shown) |
| `Stop`, `SessionStart`, `Notification` "waiting for your input" | waiting |

- **Folder trust dialog:** it appears before any hook, so the application detects it in the terminal output and shows "needs attention", with a hint to choose "Yes". This works only in the browser terminal and only before the first state.
- When the user answers in the browser terminal, the state changes to "working" immediately. In external windows this happens only at the next event.
- The browser tab title shows how many sessions need attention.
- Codex and Antigravity have no hooks and appear only as "running".

## Models and effort in the form

Implemented in `src/models.ts`.

- **Model list:** for Claude Code it comes from the account of the selected profile, through the local copy of the model catalogue that Claude Code keeps per account (`<profile folder or ~/.claude>/cache/model-catalog/<orgId>-…-cc.json`). Current models appear by alias; earlier ones are grouped separately. If the catalogue is missing or its format changes, the list from `agents.json` is used.
- **"Default" states what will be used and where it comes from**, in the order Claude Code applies them: `projects/<X>/settings.json`, the repository `.claude/settings.local.json`, the repository `.claude/settings.json`, and the `settings.json` of the profile folder. With nothing set, the effort is the one recommended for the model and the model is the one Claude Code selects for the account.
- The organisation ID used to select the catalogue stays on the server.

## Token usage

The application shows the tokens of each Claude Code session, read from the conversation files that Claude Code writes (`src/usage.ts`).
- Only the new part of each file is read. Each model response is counted once.
- **"New tokens"** = uncached input + cache writes + output. Cache reads are shown separately.
- Shown in the session list, in the terminal header and in "Usage today" on the home page, per profile.
- Only sessions launched by the application are counted. Codex and Antigravity have no count yet.

## Profile accounts

For each profile the application runs `claude auth status --json` with that profile's login folder and shows the e-mail address; organisation and plan appear on hover. Only these fields reach the interface, and the result is cached for 5 minutes.

Antigravity has no account command. The application runs `agy models` (the `probe` field of `agents.json`), which reports whether a login exists and lists the account models, and reads the e-mail address from its log.

**Default profile:** "Make default" in "Agents and profiles" places the profile first and preselects it in the form. Selection order: the last choice for the task, the agent default, the project `defaultProfile`, and the first in the list. Renaming a profile changes only its label; the ID is kept because it is referenced by sessions, assignments and the login folder name.

## File formats

**`settings.json`**:
- `port` (default 4317);
- `devRoot` (projects folder; default: the folder that contains the Orchestrator). The "+" in the sidebar lists the folders not yet registered, excluding those starting with `.` or `_` and isolated copies of another repository (which have a `.git` file instead of a folder);
- `defaultMode` (`browser` | `external`);
- `envRemove` (environment variables not passed to agents, such as those a Claude Code session leaves in the environment);
- `docsDirs` (`["docs", ""]`: repository folders searched for the project documents, in order; `""` = root);
- `tasksPerPage` (default 20);
- `language` (`en` | `pt`, default `en`): language of the interface and of the server messages, changed with the EN / PT selector at the bottom of the sidebar.

**`agents.json`**: one agent per key (`claude`, `codex`, `antigravity`):
- `command` (looked up in `PATH`; npm `.cmd` shims are unwrapped and run with Node, to avoid the quoting rules of `cmd.exe`);
- `configDirEnv` (the variable that changes the login folder; `null` = accounts cannot be separated);
- `models` (suggestions; the field accepts any value), `efforts`;
- `systemPrompt`: `flag` (passed through `{systemPrompt}`) or `firstMessage` (written to a file);
- `sessionId`: `preset` (the application chooses the UUID) or `none`;
- `args.launch`, `args.resume`, `args.login`: **lists of argument groups**. A group is included only if all its placeholders have a value. Placeholders: `{sessionId}`, `{name}`, `{model}`, `{effort}`, `{systemPrompt}`, `{firstMessage}`, `{instructionsDir}`, `{mcpConfig}`, `{settings}`, `{extraDir}` (extra folder the agent may access; Organise mode only). In Claude Code `--add-dir` accepts several folders, so it must precede another option and never come immediately before the first message;
- `probe` (optional): for agents without a JSON account command. `args` = text command listing the models as `id<tab>name` lines; `notLoggedIn` = text that indicates a missing login; `emailLog` and `emailPattern` = log file and expression for the e-mail address;
- `activityHooks`: `true` = receives the state hooks (Claude Code only);
- `args.status` (optional): command that returns the account as JSON;
- `defaultProfile` (optional): ID of the default profile;
- `profiles`: `{ "<id>": { "label": "...", "configDir": null | "perfis/<agent>-<id>" } }`. `null` uses the agent's existing login.

**`projects/<X>/project.json`**: `name`, `repoPath`, `defaultCategories`, `defaultAgent`, `defaultProfile`, `archived` (optional; hides the project from the sidebar and the home page), `docsDir` (optional; documents folder inside the repository). Optional in the same folder: `rules.md`, `mcp.json`, `settings.json`.

**`.state/`**:
- `sessions/<YYYYMMDD-HHMMSS-xxxx>/`: `session.json` (project, task, agent, profile, model, effort, mode, agent session ID, state, exit code, isolation and worktree data), `spec.json`, `instrucoes.md`, `output.log`, `launcher.json`, `exit.json`, `agent-settings.json`, `activity.json`.
- `assignments.json`: the last choice per task, used to prefill the form.

## Organise mode

On the project page, "New agent" → **"Organise the project"**.
- Launches an agent with `global/modes/organize.md`.
- Always runs in the main repository, because agent files are often excluded from git and would not exist in an isolated copy.
- Claude Code receives `--add-dir` for the project folder in the Orchestrator (`projects/<X>/`), where it writes `rules.md` and `para-global.md` (general instructions proposed for `global/`).
- Checkbox lists are converted by the agent, because their formats vary too much for an automatic converter.
- Clean-up is done project by project, with a table per file (**keep** / **move to the Orchestrator** / **delete**) approved by the user before any change. Material owned by other developers is not touched.

## Stack

**Node.js 24 + TypeScript**, `node-pty` (pseudo-terminal), `ws` (WebSocket), xterm.js in the browser, `marked` + `DOMPurify` for Markdown, Inter and JetBrains Mono served locally (`@fontsource-variable`). The interface is plain JavaScript without a build step. The interface style is described in [design/README.md](design/README.md).

- Node 24 runs TypeScript directly (type stripping), so there is no build. `tsconfig.json` is used only for type checking (`npm run check`); the code therefore cannot use `enum`, `namespace` or constructor parameter properties, and imports include the `.ts` extension.
- `node-pty` 1.1.0 ships a prebuilt Windows binary; the Visual Studio Build Tools are not required.

## Security

- The server listens only on `127.0.0.1`, because it starts shells with the user's permissions.
- Requests with an unexpected `Host` header are rejected (DNS rebinding protection).
- State changes and terminal connections are accepted only from the application page (`Origin` check), so that no other website open in the browser can start processes.
- Credentials (`perfis/`) and runtime state (`.state/`) are excluded from git.

## Known limitations

- Codex: the `agents.json` options were checked against `--help`, but the agent has not yet been used with a real account. Effort values remain to be confirmed.
- Antigravity: no hooks, so it appears only as "running", even when it asks for permission. Organise mode has not yet been tested with it.
- After a permission is approved in an external window, the state remains "needs attention" until the next agent event.

## How to run and test

Requirements: Node 24 (`node -v`). After cloning: `npm install`.

- **Run:** double-click `iniciar.cmd` (starts the server and opens the browser), or `npm start` and open `http://127.0.0.1:4317/`. Stop with Ctrl+C.
- **Type check:** `npm run check`.
- **Tests:** `npm test`. Includes an integration test that starts the server in a temporary folder and launches a fake agent (`node -e`) in a real pseudo-terminal: command, environment, profile, WebSocket input, exit code, log, resume, stop and security (`Host`/`Origin`). No AI CLI is used.
- **External window test:** `ORCH_TEST_EXTERNAL=1 node --test --test-name-pattern="janela externa" test/server.test.ts` (opens and closes a console).
- **Code:** `src/main.ts` (start-up), `src/server.ts` (HTTP, API, WebSocket, security), `src/sessions.ts` (launch, resume, stop, state), `src/launcher.ts` (runs inside the terminal and starts the agent), `src/command.ts` (arguments and executables), `src/prompt.ts` (instructions and first message), `src/git.ts` (isolated copies, merge), `src/hook.ts` (Claude Code state hook), `src/accounts.ts` (profile accounts), `src/models.ts`, `src/usage.ts`, `src/tasks.ts`, `src/config.ts`; interface in `public/`.

## Interface language

The interface is available in English and Portuguese. The language is stored in the `language` field of `settings.json` and changed with the EN / PT selector in the sidebar (`PUT /api/settings/language`).

- Every user-facing text is written where it is used, in both languages: `tr('English', 'Português')`. The server uses `tr` from `src/i18n.ts`; the interface uses the `tr` defined at the top of `public/app.js`.
- The server reads the language whenever it loads `settings.json`, so error messages, session titles, the defaults shown in the form and the notices written by the launcher follow the selected language.
- Task `status` values (`pronta`, `por-detalhar`, `bloqueada`) are data read from the task files and do not change; only their displayed label is translated.
- Session titles are stored when a session is created and keep the language of that moment.

## Conventions of this repository

- Documentation (`README.md`, `docs/`) is written in English.
- The user interface is available in English and Portuguese (see "Interface language"). Code comments and test names are currently in Portuguese.
- No personal data is committed: the local data files listed above are excluded from git and created from `examples/`.
