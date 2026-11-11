import { execFile } from 'node:child_process';
import { mkdir } from 'node:fs/promises';
import path from 'node:path';
import { HttpError, exists } from './config.ts';
import { tr } from './i18n.ts';

export interface GitResult {
  code: number;
  stdout: string;
  stderr: string;
}

export function git(cwd: string, args: string[]): Promise<GitResult> {
  return new Promise((resolve) => {
    execFile('git', ['-C', cwd, ...args], { windowsHide: true, maxBuffer: 20 * 1024 * 1024 }, (err, stdout, stderr) => {
      // Com saída diferente de 0, err.code é o código; se o git nem arrancar, é uma string (ENOENT).
      const raw = (err as { code?: unknown } | null)?.code;
      const code = err ? (typeof raw === 'number' ? raw : 1) : 0;
      resolve({ code, stdout: String(stdout), stderr: String(stderr) });
    });
  });
}

async function gitOk(cwd: string, args: string[], what: string): Promise<string> {
  const r = await git(cwd, args);
  if (r.code !== 0) throw new HttpError(500, `${what}: ${(r.stderr || r.stdout).trim()}`);
  return r.stdout.trim();
}

export interface RepoStatus {
  isRepo: boolean;
  branch: string | null;
  /** Ficheiros com alterações por commitar (inclui novos). */
  changes: number;
}

export async function repoStatus(repoPath: string): Promise<RepoStatus> {
  const inside = await git(repoPath, ['rev-parse', '--is-inside-work-tree']);
  if (inside.code !== 0 || inside.stdout.trim() !== 'true') return { isRepo: false, branch: null, changes: 0 };
  const branch = (await git(repoPath, ['rev-parse', '--abbrev-ref', 'HEAD'])).stdout.trim() || null;
  const st = await git(repoPath, ['status', '--porcelain']);
  return { isRepo: true, branch, changes: st.stdout.split('\n').filter((l) => l.trim()).length };
}

export function slugify(s: string): string {
  return (
    s
      .normalize('NFD')
      .replace(/[̀-ͯ]/g, '')
      .toLowerCase()
      .replace(/\.md$/, '')
      .replace(/[^a-z0-9]+/g, '-')
      .replace(/^-+|-+$/g, '')
      .slice(0, 50) || 'sessao'
  );
}

export interface WorktreeRef {
  repoPath: string;
  path: string;
  branch: string;
  /** Commit de onde partiu. */
  base: string;
  /** Branch do repo principal onde se vai integrar. */
  baseBranch: string;
}

/** Cria uma cópia isolada (git worktree) num branch novo, a partir do HEAD do repo principal. */
export async function createWorktree(repoPath: string, root: string, label: string): Promise<WorktreeRef> {
  const st = await repoStatus(repoPath);
  if (!st.isRepo) throw new HttpError(400, tr('This project is not a git repository: an isolated copy cannot be created.', 'Este projecto não é um repositório git: não dá para criar uma cópia isolada.'));
  if (!st.branch || st.branch === 'HEAD') throw new HttpError(400, tr('The main repository is not on a branch (detached HEAD).', 'O repo principal não está num branch (HEAD solto).'));
  const base = await gitOk(repoPath, ['rev-parse', 'HEAD'], tr('Could not read HEAD', 'Não consegui ler o HEAD'));
  const slug = slugify(label);
  let n = 1;
  let branch = `orch/${slug}`;
  let wtPath = path.join(root, slug);
  while ((await git(repoPath, ['rev-parse', '--verify', '--quiet', `refs/heads/${branch}`])).code === 0 || (await exists(wtPath))) {
    n++;
    branch = `orch/${slug}-${n}`;
    wtPath = path.join(root, `${slug}-${n}`);
  }
  await mkdir(root, { recursive: true });
  await gitOk(repoPath, ['worktree', 'add', '-b', branch, wtPath, base], tr('Could not create the isolated copy', 'Não consegui criar a cópia isolada'));
  return { repoPath, path: wtPath, branch, base, baseBranch: st.branch };
}

export interface WorktreeInfo {
  exists: boolean;
  commits: string[];
  diffStat: string;
  /** Alterações por commitar dentro da cópia (não entram num merge). */
  uncommitted: string[];
  mainBranch: string | null;
  mainChanges: number;
  merged: boolean;
}

export async function worktreeInfo(wt: WorktreeRef): Promise<WorktreeInfo> {
  const main = await repoStatus(wt.repoPath);
  const branchExists = (await git(wt.repoPath, ['rev-parse', '--verify', '--quiet', `refs/heads/${wt.branch}`])).code === 0;
  const wtExists = await exists(wt.path);
  let commits: string[] = [];
  let diffStat = '';
  let merged = false;
  if (branchExists) {
    commits = (await git(wt.repoPath, ['log', '--oneline', '--no-decorate', `${wt.baseBranch}..${wt.branch}`])).stdout.split('\n').filter(Boolean);
    diffStat = (await git(wt.repoPath, ['diff', '--stat', `${wt.baseBranch}...${wt.branch}`])).stdout.trim();
    merged = (await git(wt.repoPath, ['merge-base', '--is-ancestor', wt.branch, wt.baseBranch])).code === 0;
  }
  const uncommitted = wtExists ? (await git(wt.path, ['status', '--porcelain'])).stdout.split('\n').filter((l) => l.trim()) : [];
  return { exists: wtExists && branchExists, commits, diffStat, uncommitted, mainBranch: main.branch, mainChanges: main.changes, merged };
}

/** Merge directo no repo principal; em caso de conflito desfaz tudo e avisa. */
export async function mergeWorktree(wt: WorktreeRef): Promise<string> {
  const main = await repoStatus(wt.repoPath);
  if (main.branch !== wt.baseBranch) {
    throw new HttpError(
      409,
      tr(
        `The main repository is on branch "${main.branch}", not on "${wt.baseBranch}". Switch branches or use "Integrate with agent".`,
        `O repo principal está no branch "${main.branch}" e não no "${wt.baseBranch}". Mude de branch ou use "Integrar com agente".`,
      ),
    );
  }
  const tracked = (await git(wt.repoPath, ['status', '--porcelain', '--untracked-files=no'])).stdout.trim();
  if (tracked) {
    throw new HttpError(
      409,
      tr(
        'The main repository has uncommitted changes. Commit them (or use "Integrate with agent") before the merge.',
        'O repo principal tem alterações por commitar. Faça commit delas (ou use "Integrar com agente") antes do merge.',
      ),
    );
  }
  const r = await git(wt.repoPath, ['merge', '--no-ff', '--no-edit', wt.branch]);
  if (r.code !== 0) {
    await git(wt.repoPath, ['merge', '--abort']);
    const output = (r.stdout + r.stderr).trim();
    throw new HttpError(
      409,
      tr(
        `The merge has conflicts and was aborted (nothing changed). Use "Integrate with agent" to resolve them.\n${output}`,
        `O merge tem conflitos e foi desfeito (nada mudou). Use "Integrar com agente" para os resolver.\n${output}`,
      ),
    );
  }
  return r.stdout.trim();
}

/** Apaga a cópia e o branch. Sem force, só apaga se estiver integrado e sem alterações por commitar. */
export async function removeWorktree(wt: WorktreeRef, force: boolean): Promise<void> {
  const info = await worktreeInfo(wt);
  if (!force) {
    const n = info.uncommitted.length;
    if (n) throw new HttpError(409, tr(`The copy has ${n} uncommitted change(s).`, `A cópia tem ${n} alteração(ões) por commitar.`));
    const c = info.commits.length;
    if (c && !info.merged) throw new HttpError(409, tr(`Branch ${wt.branch} has ${c} commit(s) not yet integrated.`, `O branch ${wt.branch} tem ${c} commit(s) por integrar.`));
  }
  if (await exists(wt.path)) {
    await gitOk(wt.repoPath, ['worktree', 'remove', ...(force ? ['--force'] : []), wt.path], tr('Could not delete the copy', 'Não consegui apagar a cópia'));
  }
  await git(wt.repoPath, ['worktree', 'prune']);
  if ((await git(wt.repoPath, ['rev-parse', '--verify', '--quiet', `refs/heads/${wt.branch}`])).code === 0) {
    await gitOk(wt.repoPath, ['branch', force ? '-D' : '-d', wt.branch], tr('Could not delete the branch', 'Não consegui apagar o branch'));
  }
}
