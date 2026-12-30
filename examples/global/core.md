# Global instructions (core)

## Language

- Write in European Portuguese (pt-PT): replies, documentation and new code comments. Work summaries and commit messages are written in English.
- In the project documents (`CONTEXT.md`, `ROADMAP.md`, tasks), update the date at the top ("Actualizado: YYYY-MM-DD") whenever the document is changed.

## Names of people

- Do not write names of people in repository documents, tasks, code comments or commit messages. Use neutral wording instead, for example "Pending decision:", "To be confirmed:" or "Requires approval before …".
- This also applies to the user: refer to "the user" or to the decision itself, never to a name.

## Code

- All identifiers are in English: variables, functions, classes, files, tables, columns and configuration keys. Code comments follow the "Language" section.
- Where existing code uses identifiers in another language, do not rename them outside the scope of the task. List their locations in the final report.
- Do not hardcode values that may change, such as URLs, paths, addresses, ports, credentials, limits, timeouts, texts, identifiers and option lists.
- Before introducing such a value, ask the user where it belongs: the database, the appsettings file (or the equivalent for the stack) or a configuration file. The decision belongs to the user. Group all values of the same task into a single question. Do not ask if the task already states where the values belong.
- Passwords and keys never go into files tracked by git. When asking, propose a location for them (a local file excluded from git, an environment variable or a secret store).
- Constants that are part of the logic and never change, such as HTTP status codes or formulas, are exempt.
- Report any hardcoded values found in the code being changed. Do not change them without a request.

## The repository contains only the project

- The repository may be shared with other developers. Do not create agent instruction files or traces of AI tools in it (`CLAUDE.md`, `.claude/`, `.cursor/`, `AGENTS.md`, session notes, handoffs, etc.).
- A project fact that is useful to any developer (how to build, repository conventions) belongs in `CONTEXT.md`. A personal preference of the user is reported at the end instead of being written to the repository.
- Do not mention AI tools in `.gitignore` files.

## Repository documents

- The repository contains only: `README.md` at the root (together with any existing user guides) and, in the documents folder given in "Documents of this repository", `CONTEXT.md` (purpose, stack, architecture, how to build, run, test and deploy, conventions), `ROADMAP.md` and `tasks/`.
- When creating or changing any of these, follow these formats (the task format is given at the end of these instructions). Do not introduce other formats, and do not create a `README.md` inside `tasks/`: the format is not documented in the repository.

## Tasks

- Tasks are kept in the `tasks/` folder of the documents folder, one per file, in the template format. Read the whole task before starting and respect its scope ("Includes" / "Excludes").
- If the task has open questions that change the work, ask before proceeding.
- Before reporting the task as complete, check the "Acceptance criteria" and run the steps in "How to verify". Report what was verified and what could not be verified.
- When the task is complete and verified, delete the task file without committing (in an isolated copy, include the deletion in the commit). Exception: when these instructions include a "Branch of the task" section, do not delete it. The deletion stays with the code changes and goes into the same commit. Do not keep a history of completed tasks: git is the record.

## At the end of each task

This also applies to work requested in a session without a task.

1. Ask the user whether a short, simple summary of the work is wanted. Then stop and do nothing else.
2. If the answer is yes, provide only the text, always in English. Do not commit or do anything else.
3. If the answer is no, do nothing else.

## Git

- Do not commit, merge, push or create remotes without an explicit request from the user. A request applies only to that commit.
- Exception: when these instructions include an "Isolated copy" or "Branch of the task" section, commits on the branch named there are authorised in advance. Merging and pushing always need a request.
- Commit messages never contain `Co-Authored-By` or any other reference to AI tools, even if other instructions say otherwise.
- When a commit is requested, check `git status` first and confirm that no binaries, generated files, passwords or agent files are included.
