import { readFile, readdir } from 'node:fs/promises';
import path from 'node:path';
import { HttpError, exists } from './config.ts';
import { tr } from './i18n.ts';

export interface TaskSummary {
  file: string;
  id: string;
  title: string;
  status: string;
  priority: string;
  type: string;
  meta: Record<string, string>;
}

export interface TaskFull extends TaskSummary {
  body: string;
}

export const LAUNCHABLE_BLOCKED_STATUS = 'por-detalhar';

function stripComment(v: string): string {
  const t = v.trim();
  if (t.startsWith('"') || t.startsWith("'")) {
    const end = t.indexOf(t[0], 1);
    return end > 0 ? t.slice(1, end) : t;
  }
  const i = t.search(/\s#/);
  return (i >= 0 ? t.slice(0, i) : t).trim();
}

/** Lê o bloco `---` do topo (só chave: valor numa linha, que é o que o template das tasks usa). */
export function parseFrontmatter(text: string): { meta: Record<string, string>; body: string } {
  const t = text.replace(/^﻿/, '');
  const m = /^---\r?\n([\s\S]*?)\r?\n---[ \t]*(?:\r?\n|$)/.exec(t);
  if (!m) return { meta: {}, body: t };
  const meta: Record<string, string> = {};
  for (const line of m[1].split(/\r?\n/)) {
    const kv = /^([A-Za-z_][\w-]*)\s*:\s*(.*)$/.exec(line);
    if (kv) meta[kv[1]] = stripComment(kv[2]);
  }
  return { meta, body: t.slice(m[0].length) };
}

export function isTaskFileName(file: unknown): file is string {
  return typeof file === 'string' && /^[^\\/:*?"<>|]+\.md$/i.test(file) && !file.startsWith('.') && !/^readme\.md$/i.test(file); // o README explica a pasta, não é uma task
}

function summarize(file: string, meta: Record<string, string>, body: string): TaskSummary {
  const heading = /^#\s+(.+)$/m.exec(body)?.[1]?.trim();
  return {
    file,
    id: meta.id ?? (/^(\d+)/.exec(file)?.[1] ?? ''),
    title: meta.title || heading || file.replace(/\.md$/i, ''),
    // Sem estado conta como por detalhar: uma ideia solta não se lança.
    status: meta.status || LAUNCHABLE_BLOCKED_STATUS,
    priority: meta.priority ?? '',
    type: meta.type ?? '',
    meta,
  };
}

/** docsPath = pasta dos documentos do projecto (a raiz do repo ou, por exemplo, docs/). */
export async function listTasks(docsPath: string): Promise<TaskSummary[]> {
  const dir = path.join(docsPath, 'tasks');
  let files: string[];
  try {
    files = (await readdir(dir)).filter(isTaskFileName);
  } catch {
    return [];
  }
  const out: TaskSummary[] = [];
  for (const file of files.sort((a, b) => a.localeCompare(b, 'pt', { numeric: true }))) {
    const { meta, body } = parseFrontmatter(await readFile(path.join(dir, file), 'utf8'));
    out.push(summarize(file, meta, body));
  }
  return out;
}

export async function readTask(docsPath: string, file: string): Promise<TaskFull> {
  if (!isTaskFileName(file)) throw new HttpError(400, tr('Invalid task name', 'Nome de task inválido'));
  const full = path.join(docsPath, 'tasks', file);
  if (!(await exists(full))) throw new HttpError(404, tr(`Task not found: ${file}`, `Task não encontrada: ${file}`));
  const { meta, body } = parseFrontmatter(await readFile(full, 'utf8'));
  return { ...summarize(file, meta, body), body };
}

/** Lê um documento do projecto (CONTEXT.md, ROADMAP.md) da pasta dos documentos; null se não existir. */
export async function readRepoDoc(docsPath: string, name: string): Promise<string | null> {
  try {
    return await readFile(path.join(docsPath, name), 'utf8');
  } catch {
    return null;
  }
}
