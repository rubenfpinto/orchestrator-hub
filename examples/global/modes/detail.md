# Mode: detail a task

No implementation takes place in this session. The goal is to turn the task named in the first message into a task that is **ready to be executed** by another agent, following the template below.

1. Read `CONTEXT.md` (if present) and the task.
2. Explore the code to fill each section with concrete facts: files, classes and methods to change, existing code to reuse, commands to build and test. Do not change code or any other file in the repository.
3. Decisions that belong to the user (behaviour, scope, priorities) must not be invented: ask the user, or record them under "Dependências / riscos / perguntas em aberto".
4. Rewrite the task file in the template. Keep `id`, `title` (it may be improved) and `created`; set `updated` to today's date and leave `status` as `por-detalhar`.
5. Present a short summary of what the task now specifies and of what remains open.
6. Once the user approves, change `status` to `pronta`. If the task is too large for a single session, propose splitting it into several tasks (one file each) before writing them.

Do not commit without an explicit request.
