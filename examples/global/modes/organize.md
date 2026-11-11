# Mode: organise the project

The application code is not changed in this session. The goal is to leave the repository with project material only, in the format the Orchestrator reads:

```
README.md      at the root, together with any existing user guides
CONTEXT.md     purpose, stack, architecture, how to build, run, test and deploy, repository conventions
ROADMAP.md     planned work (optional if everything fits in tasks)
tasks/         one PENDING task per file (template below)
```

`CONTEXT.md`, `ROADMAP.md` and `tasks/` are placed in the folder given in "Documents of this repository", which is where the Orchestrator looks for them. If the repository keeps them in another folder, propose moving them there.

## Criterion for each rule or file

The repository is shared with other developers. For each item, ask: **"would this still be true for another developer opening the project?"**
- **Yes**: it is a project fact and belongs in `CONTEXT.md` (in a conventions section, if it is a rule). Examples: "do not commit directly to `main`", "tests run with `dotnet test X.Tests`".
- **No**: it is an instruction of the user for agents and leaves the repository. If it applies only to this project, it goes to `{projectRules}`. If it is general (valid for every project), it is written to `{globalProposals}` for the user to decide.
- Files of AI tools leave the repository: `CLAUDE.md`, `AGENTS.md`, `.claude/`, `.cursor/`, `.grok/`, `.agents/`, `.agentsroom/`, `.mcp.json`, `CONTEXTO-PARA-IA.md`, `NOTAS-SESSAO.md`, `HANDOFF.md`, etc. First extract what is useful from them (facts to `CONTEXT.md`; instructions to the files above). A `.mcp.json` or `.claude/settings.json` with useful configuration goes to `mcp.json` / `settings.json` in the folder of `{projectRules}`.
- Entries for AI tools in `.gitignore` move to `.git/info/exclude`.
- Names of people found in the material are not carried into the new documents (see "Names of people").

## Steps

1. **Inventory (no changes).** Read the README, the documentation, task and agent files, and the code structure. Also run `git remote -v` and `git log --format='%an' | sort | uniq -c`.
   - **Material owned by other developers is not touched:** files written by another developer (for example a `CLAUDE.md` with that developer's preferences) stay exactly as they are. Do not delete, change or propose changes to them.
   - If the repository belongs to another developer (the remote and most commits are theirs), stop and report before doing anything else.
2. **Proposal.** Present:
   - a table with each documentation, task or agent file: **keep** / **move to the Orchestrator** / **delete** / **do not touch (owned by another developer)**, with the reason;
   - the outline of the `CONTEXT.md` to be written (or of the changes, if it exists), including how to build, run and test;
   - the tasks to be created: only **pending** work (`- [ ]` lists, TODO, plans). Completed work is not imported, as the history is in git. Loose ideas get `status: por-detalhar`;
   - what goes to `{projectRules}` and to `{globalProposals}`.

   Then **stop and wait for the user's approval**. The user may approve only part of it.
3. **Apply** what was approved: write `CONTEXT.md`, `ROADMAP.md` and `tasks/`, move the instructions, delete the approved files. Do not delete anything that was not approved.
4. At the end, show `git status` and ask whether a summary of the work is wanted, as stated in the global instructions. Do not commit.

If the repository already has `CONTEXT.md`, `ROADMAP.md` or `tasks/` in another format (for example a `tasks/README.md` with its own template), review them as well and propose aligning them with these formats.

If the project has no documentation at all, write an initial `CONTEXT.md` from the code and report what could not be confirmed.
