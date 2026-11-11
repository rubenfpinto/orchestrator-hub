import { readFile } from 'node:fs/promises';
import path from 'node:path';
import { HttpError } from './config.ts';
import { tr } from './i18n.ts';
import { paths } from './paths.ts';

export interface SystemPrompt {
  text: string;
  /** Ficheiros incluídos, pela ordem (para a pré-visualização). */
  parts: string[];
}

async function readOptional(file: string): Promise<string | null> {
  try {
    return (await readFile(file, 'utf8')).replace(/^﻿/, '').trim();
  } catch {
    return null;
  }
}

/** Pasta, dentro de global/, com as instruções de cada modo. */
const MODES_DIR = 'modes';
/** Modos com instruções próprias, guardadas em global/modes/. */
export type PromptMode = 'detail' | 'organize';
const MODE_FILES: Record<PromptMode, string[]> = {
  detail: ['detail.md'],
  organize: ['organize.md'],
};
/** Vai em todas as sessões: qualquer agente pode ter de criar ou alterar uma task, e tem de saber o formato. */
const TASK_TEMPLATE = 'task-template.md';

const inDir = (d: string) => (d ? `in \`${d}/\`` : 'at the repository root');
const toDir = (d: string) => (d ? `to \`${d}/\`` : 'to the repository root');

/**
 * Diz ao agente em que pasta do repo ficam o CONTEXT.md, o ROADMAP.md e as tasks ("" = raiz).
 * currentDir = onde estão hoje, se for outra (só no modo organizar, que os pode mudar de pasta).
 */
export function docsLocationSection(docsDir: string, currentDir?: string): string {
  const lines = [
    `In this repository, \`CONTEXT.md\`, \`ROADMAP.md\` and the \`tasks/\` folder are kept ${inDir(docsDir)}. ` +
      'Whenever these instructions refer to them, that is the folder where they are found or created. `README.md` always stays at the root.',
  ];
  if (currentDir !== undefined && currentDir !== docsDir) {
    lines.push(`They are currently ${inDir(currentDir)}. Include in the proposal moving them ${toDir(docsDir)} with \`git mv\`, so that their history is preserved.`);
  }
  return '# Documents of this repository\n\n' + lines.join('\n\n');
}

/** Caminho de um documento do projecto relativo à raiz do repo, para as mensagens ao agente. */
export function docsRelPath(docsDir: string | undefined, rel: string): string {
  return docsDir ? `${docsDir}/${rel}` : rel;
}

/**
 * core.md + onde estão os documentos + categorias escolhidas + rules.md do projecto (se existir)
 * + instruções do modo + template das tasks.
 * Nos ficheiros dos modos, {chave} é substituído pelo valor em vars.
 */
export async function buildSystemPrompt(
  categories: string[],
  projectId?: string,
  mode?: PromptMode,
  vars: Record<string, string> = {},
  docs?: { dir: string; currentDir?: string },
): Promise<SystemPrompt> {
  const sections: string[] = [];
  const parts: string[] = [];

  const core = await readOptional(path.join(paths.global(), 'core.md'));
  if (core) {
    sections.push(core);
    parts.push('global/core.md');
  }
  if (docs) sections.push(docsLocationSection(docs.dir, docs.currentDir));
  for (const cat of categories) {
    if (!/^(stacks|topics)\/[\p{L}\p{N} ._-]+$/u.test(cat)) throw new HttpError(400, tr(`Invalid category: ${cat}`, `Categoria inválida: ${cat}`));
    const text = await readOptional(path.join(paths.global(), `${cat}.md`));
    if (text === null) throw new HttpError(400, tr(`Category not found: ${cat}`, `Categoria não encontrada: ${cat}`));
    sections.push(text);
    parts.push(`global/${cat}.md`);
  }
  if (projectId) {
    const rules = await readOptional(path.join(paths.projects(), projectId, 'rules.md'));
    if (rules) {
      sections.push(`# Rules for this project\n\n${rules}`);
      parts.push(`projects/${projectId}/rules.md`);
    }
  }
  if (mode) {
    for (const name of MODE_FILES[mode]) {
      const text = await readOptional(path.join(paths.global(), MODES_DIR, name));
      if (text === null) throw new HttpError(500, tr(`Missing file global/${MODES_DIR}/${name}`, `Falta o ficheiro global/${MODES_DIR}/${name}`));
      sections.push(text.replace(/\{(\w+)\}/g, (m, k: string) => vars[k] ?? m));
      parts.push(`global/${MODES_DIR}/${name}`);
    }
  }
  const template = await readOptional(path.join(paths.global(), MODES_DIR, TASK_TEMPLATE));
  if (template) {
    sections.push(template);
    parts.push(`global/${MODES_DIR}/${TASK_TEMPLATE}`);
  }
  return { text: sections.join('\n\n---\n\n'), parts };
}

export interface FirstMessageInput {
  kind: 'task' | 'free' | 'integrate' | 'detail' | 'organize';
  taskFile?: string;
  taskTitle?: string;
  hasContext: boolean;
  /** Pasta do repo com o CONTEXT.md e as tasks ("" ou em falta = raiz). */
  docsDir?: string;
  /** Preenchido quando as instruções não vão por opção do CLI e o agente as tem de ler de um ficheiro. */
  instructionsFile?: string;
  /** O agente trabalha numa cópia isolada (git worktree). */
  worktree?: { branch: string; baseBranch: string };
  /** Outros agentes a trabalhar na mesma pasta (e no mesmo branch) neste momento. */
  sharedWith?: string[];
  /** kind = integrate: o branch a juntar ao repo principal. */
  integrate?: { branch: string; baseBranch: string };
}

/**
 * Primeira mensagem, sempre numa só linha e curta: manda ler os ficheiros em vez de os colar,
 * porque no Windows a linha de comandos inteira tem de caber em 32 767 caracteres.
 */
export function buildFirstMessage(i: FirstMessageInput): string {
  const out: string[] = [];
  const context = docsRelPath(i.docsDir, 'CONTEXT.md');
  const task = docsRelPath(i.docsDir, `tasks/${i.taskFile}`);
  if (i.instructionsFile) {
    out.push(`First, read the file ${i.instructionsFile} and follow it as rules for the whole session (these are the user's instructions for agents; do not copy them into the repository).`);
  }
  if (i.worktree) {
    out.push(
      `This is an isolated copy of the repository (git worktree, branch ${i.worktree.branch}), because other agents may be working at the same time in other copies. ` +
        `Do not commit, merge or push without an explicit request. Integration into ${i.worktree.baseBranch} happens later and includes only what is committed on this branch. ` +
        'Generated folders (dependencies, builds) may not exist yet in this copy.',
    );
  }
  if (i.sharedWith?.length) {
    out.push(
      `Warning: another agent is working at the same time in this same folder and branch (${i.sharedWith.join('; ')}). ` +
        "Do not touch that agent's work; re-read a file before editing it; if a commit is requested, stage only the files changed in this session (no git add -A or git add .); do not use git checkout, reset or stash, and do not switch branches.",
    );
  }
  if (i.kind === 'integrate' && i.integrate) {
    const { branch, baseBranch } = i.integrate;
    out.push(
      `Integrate branch ${branch} into ${baseBranch} in this repository (git merge --no-ff ${branch}). This merge is the only commit requested. ` +
        'If there are conflicts, resolve them preserving the intent of both sides and explain the decisions taken. ' +
        (i.hasContext ? `Afterwards, run the verification described in ${context}. ` : '') +
        'Do not push.',
    );
  } else if (i.kind === 'detail') {
    out.push(`Detail mode: detail the task ${task} of this repository, following the instructions of the "detail" mode. Do not change code.`);
  } else if (i.kind === 'organize') {
    out.push('Organise mode: organise this repository following the instructions of the "organise" mode. Start with the inventory and present the proposal before changing any file.');
  } else if (i.kind === 'task') {
    const title = (i.taskTitle ?? '').replace(/\s+/g, ' ').trim();
    const read = i.hasContext ? `Read ${context} first and then ${task}` : `Read ${task} (this repository has no CONTEXT.md yet)`;
    out.push(`Carry out the task ${title ? `"${title}" ` : ''}of this repository. ${read}, and follow what it states.`);
  } else {
    out.push(
      i.hasContext
        ? `Read ${context} of this repository and summarise the state of the project in a few lines. Then wait for instructions.`
        : 'This repository has no CONTEXT.md yet. Look through its structure and summarise in a few lines what it is. Then wait for instructions.',
    );
  }
  return out.join(' ');
}
