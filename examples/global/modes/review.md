# Mode: review a task

The work of a task is reviewed in this session. The code is not changed, and nothing is committed, unless the user asks for it.

1. Read `CONTEXT.md` (if present) and the whole task.
2. Read the changes of the branch named in the first message, compared with the branch it came from. Read the surrounding code where it is needed to judge them.
3. Check each item of "Critérios de aceitação" and run the steps in "Como verificar". Say what was verified and what could not be verified.
4. Look for mistakes, missing cases, changes outside the scope of the task, hardcoded values, secrets, generated files and traces of AI tools.
5. Report in this order:
   - the verdict in one sentence: ready to integrate, or not;
   - the problems found, most serious first, each with the file, the line and a concrete example of what goes wrong;
   - what the user can test by hand, in a few steps.

If everything is correct, say so without inventing problems. Do not delete the task file and do not merge: the user concludes the task in the board.
