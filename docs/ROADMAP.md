# Orchestrator — roadmap

Updated: 2026-12-30. The design is described in [CONTEXT.md](CONTEXT.md).

## Current status

- **Online platform in progress** (branch `platform-dotnet`, folders `server/` and `web/`): .NET 10 hub and runner with a React PWA.
- **What works:** account with two-factor login, pairing of PCs, projects and tasks, start / resume / stop of agents, agents that survive a restart of the runner, terminal on PC and phone, session states, push notifications, runner installer, isolated copies with integration from the hub, token usage per session and per day, profiles with login from the hub, model list of each account, registering and archiving projects, Organise mode and instruction categories, preview, last choice per task, paginated tasks, chat with approvals and questions answered from the hub, changes and files of a project (read-only), limits per PC, project and account with a queue, tokens per project, per role and per day, task board per project and global with one branch per task and a review mode, roles editable on the PC and in the hub, illustrated room per project.
- **Tested with the real Claude Code** (2.1.358, Haiku, in a throwaway repository): folder trust, chat, permissions, questions, plan approval, stop, resume, a restart of the hub and the runner with an open request, and one task through the whole board (commit on its branch, automatic move to review, review by an agent, completion), and the reviewer, which had no `Edit`, `Write` or `NotebookEdit` tool, also after being resumed. The manager too: one plan with a new task and its review, from the request to the integration, without permission requests. Everything else was tested with a fake agent, on one Windows PC.
- **What was not tested:** the manager with the real Claude Code in a plan with corrections, several tasks or steps in parallel, a real phone and push service, the hub behind the real Tailscale, more than one PC, a real agent login, a real agent in an isolated copy, conflicts and tasks in parallel with real agents, the runner installer on a clean PC and after a real Windows login.
- **Hosting:** the hub runs in Docker on a separate mini PC with Linux, reached through Tailscale ([deploy/hub/README.md](../deploy/hub/README.md)). Tested on Ubuntu (WSL 2) with throwaway data: account, login behind the headers of an HTTPS proxy, a Windows runner, automatic start, update with backup, restore. Left: install it on the mini PC (001).
- **How to continue:** read "Online platform" in [CONTEXT.md](CONTEXT.md#online-platform), then follow the order in "Order of work" below. Each step has a file in [tasks/](tasks/).
- **Runner on Linux and macOS (015, in progress):** built for the three systems. On Ubuntu (WSL 2) all the tests pass, and the install script was tested for real: install, connection, restart after a failure, update with an agent running, uninstall. Left: GitHub Actions (needs a push), everything on macOS, and the real Claude Code on both.
- **Tests of the platform:** 91 pass and 2 are skipped (`dotnet test server/Orchestrator.Tests`). The skipped ones install, update and uninstall the runner (one for Windows, one for Linux and macOS); see [deploy/runner/README.md](../deploy/runner/README.md).
- **Version 1 remains in use** until the platform reaches parity (task 006).

Version 1:

- **Next step:** validate the "Organise the project" mode on further repositories and refine `global/modes/organize.md` with the findings.
- **Tests:** 27 pass and 1 is skipped (`npm test`).
- **Start the application:** `iniciar.cmd`. Restart it after each code update.

## Online platform

Goal: control the projects of several PCs from any PC or phone, while the agents and the subscriptions stay on each PC. The architecture is described in [CONTEXT.md](CONTEXT.md#online-platform).

Target workflow: the user opens the hub, chooses a team (PC) and a project, and talks to its manager. The manager divides the work among roles within the limits. The user sees every agent in the team room and can talk to any of them directly.

### Order of work

| Order | Task | Can start |
|---|---|---|
| 1 | 006 Parity with version 1 (features done; left: use it on real projects, then remove version 1 with approval) | Now |
| 2 | 001 Hub on the mini PC (scripts and guide done; the user installs it) | Now |
| 3 | 015 Runner on macOS and Linux | Now |
| 4 | 013 Releases | After 001; 015 needs published releases for its install script |
| 5 | 002 Real agent and phone | After 001; the part without the phone can be done earlier |

Tasks marked `por-detalhar` must be detailed with the user before any code is written. When a task is complete, delete its file, tick its item below and update "Current status".

### Decisions taken

- .NET 10 for the hub and the runner, React for the interface. Version 1 (Node.js) is replaced, not extended.
- The runner supports Windows, Linux and macOS on Apple Silicon (015). On macOS and Linux it is installed with a script.
- One team per PC. Teams do not see each other; only the hub sees all of them.
- Installable PWA with mandatory two-factor login and push notifications.
- A role (architect, frontend, developer, tests, documentation, deploy) is a profile of instructions, model and effort, started only when a task needs it. By default one developer and one reviewer work on a task.
- One manager per project, idle until it receives a message or an agent finishes. It receives summaries, not logs. After the user approves its plan it follows it alone; anything outside the plan, merge and push need approval.
- Agents keep the connectors of the account (Notion, browser, ...), also when the manager starts them.
- Limits are enforced by code, not by the agents: per project, per PC and per account. Defaults: 2, 3 and 4. An agent waiting for the user does not count.
- A task runs in the project folder, on its own branch, one at a time per project. In parallel only when the user orders it, or when the manager finds that small tasks allow it.
- Agents may commit on their own `orch/...` branches. Merge and push still need the approval of the user.

**Stage 1 — Remote access**
- [x] Hub: account with TOTP and recovery codes, lockout, rate limit, audit log.
- [x] Pairing of a PC with a one-time code; outbound connection from the runner, with automatic reconnection.
- [x] Projects, tasks, start, resume and stop of sessions; terminal in the browser with a message box and extra keys for phones.
- [x] Session states and push notifications (needs attention, finished, failed).
- [x] First version of the team room (running agents and their state).
- [x] Docker image of the hub, with install, update, backup and restore scripts.
- [ ] Install the hub on the mini PC (001).
- [ ] Test push on a real phone and a session with a real agent (002).
- [x] Terminals in a separate process, so that updating or restarting the runner does not stop the agents.
- [x] Runner installer (Inno Setup), with automatic start at Windows login.
- [ ] Runner on macOS and Linux (015).
- [x] Isolated copies and integration: agents commit on their own `orch/...` branch; merge, integration agent and deletion from the hub.
- [x] Token usage per session, and per profile and day.
- [x] Profiles: account of each one, login in the terminal, create, rename and make default.
- [x] Model list of the selected profile, with the value and origin of the defaults.
- [x] Registering and archiving projects from the hub.
- [x] Organise mode and instruction categories.
- [x] Preview, last choice per task and paginated tasks.
- [ ] Parity with version 1 (006): checked by the user on real projects; version 1 removed with approval. The external window was left out unless the user asks for it.

**Stage 2 — Chat and files**
- [x] Interface mock-up for chat, board, room, files and limits, approved by the user (`docs/design/mockup/`).
- [x] Chat view built from the conversation files of the agent; permissions, questions and plans answered without using the terminal.
- [x] Changes and all files of a project, read-only (files are edited on each PC), limited to the project folders and without secrets.
- [ ] Passkeys as an alternative to the authenticator code.

**Stage 3 — Limits and board**
- [x] Limits and queue per project, PC and account, set in the hub. Tokens per project and per day.
- [x] Task board per project and global, with one branch per task, countdown before each launch and review mode.

**Stage 4 — Roles**
- [x] Roles, reviewer, illustrated team room.
- [ ] Release process: one fixed script per project type (tests, version, build, installer, checksum, notes, installation guide), started by a `/release` skill (013).

**Stage 5 — Manager**
- [x] Manager per project: conversation, approved plan, tools, notices, request to integrate.
- [x] One short plan with the real Claude Code (Haiku).

## Phase 1 — Version 1

Goal: project list, tasks, launching an agent and showing its terminal in the browser.

- [x] Stack: Node.js 24 + TypeScript + `node-pty` + xterm.js.
- [x] Formats of `agents.json`, `projects/<X>/project.json` and `.state/`.
- [x] Local server on `127.0.0.1` only, with `Host` and `Origin` checks.
- [x] Project list with the `CONTEXT.md`, the `ROADMAP.md` and the tasks of each repository; "+" to register folders of the projects folder.
- [x] Task assignment: agent, profile, model, effort, categories and launch location, remembered per task.
- [x] "Start" and "Preview" (command, instructions and first message); "Free session" per project.
- [x] **Two launch modes:** terminal in the browser (survives closing the browser) and external window (survives the server).
- [x] Session ID in `.state/`; "Resume in the browser" / "Resume outside". Terminal log kept and viewable afterwards.
- [x] Profiles per agent, with login in the browser or outside.
- [x] `projects/<X>/mcp.json` and `settings.json` passed to Claude Code.
- [x] Tasks with `status: por-detalhar` (or without a status) cannot be assigned.
- [x] **Several agents per project:** by default in the main repository, on the same folder and branch (a later agent is warned about the others). Optionally in an isolated copy (`git worktree`, branch `orch/<task>`), with "Integrate…" (direct merge or integration agent) and "Delete copy".
- [x] States from Claude Code hooks: working / needs attention / waiting; count in the browser tab title.
- [x] Account of each profile in "Agents and profiles".
- [x] **"Detail"** for `por-detalhar` tasks and **"Organise the project"** on the project page, with instructions in `global/modes/`.
- [x] Token usage per Claude Code session (session list, terminal, "Usage today").
- [x] Renaming profiles; default profile per agent.
- [x] Model list from the account of the selected profile; "Default" states the model and effort and their source.
- [x] Archiving projects.
- [x] The task template and the repository document rules are sent in every session.
- [x] Agents do not commit on their own; commit messages contain no `Co-Authored-By`; at the end of each task the agent offers a summary in English.
- [x] The folder trust dialog appears as "needs attention".
- [x] Antigravity (`agy`) supported, with account and model detection.
- [x] Code rules: English identifiers, no hardcoded values (the agent asks where each value belongs).
- [x] Project documents (`CONTEXT.md`, `ROADMAP.md`, `tasks/`) normally in `docs/`, with the repository root still supported.
- [x] Isolated copies of other repositories are excluded from the list of folders to register.
- [x] Paginated task list (`tasksPerPage` in `settings.json`).
- [x] Local data excluded from git and created from `examples/` on first start.
- [x] Interface and server messages in English and Portuguese, with a language selector (`language` in `settings.json`).

Pending:

- [ ] Choose the preferred launch mode (browser or external window) after extended use.
- [ ] Antigravity: test the Organise mode.
- [ ] Codex: use it with a real account and confirm the effort values.

## Phase 2 — Importing and cleaning up repositories

Project by project, always with a table per file (keep / move to the Orchestrator / delete) approved before any change. This is done with "Organise the project": the agent takes the inventory, presents the table and changes only what is approved.

- [x] Organise mode: inventory; `CONTEXT.md` and `ROADMAP.md`; tasks from existing lists and plans; instructions for `projects/<X>/rules.md`; initial `CONTEXT.md` from the code when there is no documentation.
- [ ] Review `global/modes/organize.md` and `global/modes/detail.md` after the first uses.
- [ ] Run it on each registered project, starting with small projects and then those with extensive documentation.
- [ ] Remove agent files from the repositories (`CLAUDE.md`, `.claude/`, `.cursor/`, `.grok/`, `.agents/`, `.agentsroom/`, session notes, handoff files), moving any instructions to the Orchestrator.
- Material owned by other developers is not touched.

## Design

- [x] Two style references compared (see [design/README.md](design/README.md)); the Dovetail style was chosen and applied to the interface.

## Phase 3 — After version 1

- [x] When a task is complete, the agent deletes the task file without committing; the deletion goes into the same commit as the code.
- [x] **Task board**: built in the online platform. See "Task board" in [CONTEXT.md](CONTEXT.md#online-platform).
- [x] **Manager per project**: done in the online platform (Stage 5). The original idea:
  - One Claude chat per project, in the main repository and in the browser terminal, switchable and configurable (agent, profile, model, effort) in the project settings.
  - Launching a task sends the request to the manager, which launches the agents through Orchestrator tools (MCP server: launch, list, agent summary, send message, integrate, delete copy, stop).
  - Rules: **it asks for authorisation before integrating**; **it launches only what it is asked to**, or asks whether a task should be split.
  - To limit usage: Sonnet by default; notified only when an agent finishes or exits (permissions go to the user); receives summaries (state, commits, files) instead of logs; queued requests are delivered only when it is waiting.
  - Before deciding: measure the usage of individual agents in "Usage today".
- [ ] Instruction categories in `global/stacks` and `global/topics`.
