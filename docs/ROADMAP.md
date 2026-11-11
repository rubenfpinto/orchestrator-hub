# Orchestrator — roadmap

Updated: 2026-11-11. The design is described in [CONTEXT.md](CONTEXT.md).

## Current status

- **Version 1 is functional:** project list, tasks, assignment, launch in the browser or in an external window, resume, profiles, isolated copies, session states and token usage.
- **Next step:** validate the "Organise the project" mode on further repositories and refine `global/modes/organize.md` with the findings.
- **Tests:** 27 pass and 1 is skipped (`npm test`).
- **Start the application:** `iniciar.cmd`. Restart it after each code update.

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
- [ ] **Task board** with the tasks of every project:
  - Columns: To do, In progress, In review, Done. Tasks not yet on the board are listed alongside, filterable by project, and are dragged onto the board.
  - The application watches the `tasks/` folders of every repository and updates the board when a task changes.
  - When a task changes column, a notice with a countdown (a few seconds, configurable) offers "Launch now" and "Cancel". At the end of the countdown the application opens a terminal in the project:
    - **In progress:** an agent carries out the task, as with "Start task", using the stored assignment (agent, profile, model, effort).
    - **In review:** an agent reviews the work, with new instructions in `global/modes/review.md`: it inspects the diff, checks the acceptance criteria and runs "How to verify". It may be a different agent or model from the one that did the task.
    - **Done:** no terminal. The application deletes the task file, if it still exists, and shows the work summary.
  - Automatic transition: when the execution agent finishes, the task moves to "In review".
  - Decisions taken:
    - **The column of each task is stored only in the Orchestrator** (`projects/<X>/`), not in the repository. The task `status` in the repository does not change with the board.
    - **One board per project**, on the project page, and a **global board** with the tasks of every project. On the global board each project has a colour (on the card and in a project filter). Both show the same state.
    - **Task deletion:** the execution agent no longer deletes the task. The review agent or the application deletes it:
      - if everything is correct, the reviewer reports it, asks whether the user wants to test, and asks for permission to delete the task; it deletes it only after approval;
      - the application deletes it when it moves to "Done", if it still exists.

      The "Tasks" section of `core.md` changes when the board and `review.md` exist.
    - **`por-detalhar` tasks are not listed for the board.** They are detailed first; only `pronta` tasks can be dragged.
    - **Main repository or isolated copy:** chosen at launch time. The task card offers the choice when it is dragged to "In progress", next to the countdown notice.
  - It covers part of what the project manager would do, at a lower cost. The board comes first; the manager is reconsidered afterwards.
  - **When:** after several projects have been organised in Phase 2.
- [ ] **Manager per project** (deferred because of its usage cost; individual agents are tried first). The idea:
  - One Claude chat per project, in the main repository and in the browser terminal, switchable and configurable (agent, profile, model, effort) in the project settings.
  - Launching a task sends the request to the manager, which launches the agents, always in isolated copies, through Orchestrator tools (MCP server: launch, list, agent summary, send message, integrate, delete copy, stop).
  - Rules: **it asks for authorisation before integrating**; **it launches only what it is asked to**, or asks whether a task should be split.
  - To limit usage: Sonnet by default; notified only when an agent finishes or exits (permissions go to the user); receives summaries (state, commits, files) instead of logs; queued requests are delivered only when it is waiting.
  - Before deciding: measure the usage of individual agents in "Usage today".
- [ ] Instruction categories in `global/stacks` and `global/topics`.
