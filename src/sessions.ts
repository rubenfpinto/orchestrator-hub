import { randomUUID } from 'node:crypto';
import { execFile, spawn as cpSpawn } from 'node:child_process';
import { createWriteStream, type WriteStream } from 'node:fs';
import { mkdir, open, readdir, readFile, writeFile } from 'node:fs/promises';
import path from 'node:path';
import * as pty from 'node-pty';
import type { WebSocket } from 'ws';
import {
  HttpError,
  exists,
  getAgent,
  isSafeName,
  loadProject,
  loadSettings,
  profileConfigDir,
  readJson,
  resolveDocsDir,
  writeJson,
  type AgentDef,
  type Mode,
  type ProjectDef,
  type Settings,
} from './config.ts';
import { COMMAND_LINE_LIMIT, buildSpawn, commandLineLength, fillTemplate, previewCommand, resolveExecutable } from './command.ts';
import { createWorktree, mergeWorktree, repoStatus, removeWorktree, slugify, worktreeInfo, type WorktreeInfo, type WorktreeRef } from './git.ts';
import { APP_DIR, LAUNCHER, paths } from './paths.ts';
import { buildFirstMessage, buildSystemPrompt } from './prompt.ts';
import { claudeSessionUsage, type Usage } from './usage.ts';
import { LAUNCHABLE_BLOCKED_STATUS, readTask } from './tasks.ts';
import { getLanguage, tr, type Language } from './i18n.ts';

/** detail = detalhar uma task por-detalhar; organize = organizar o repo (Fase 2). */
export type SessionKind = 'task' | 'free' | 'login' | 'integrate' | 'detail' | 'organize';
export type SessionStatus = 'running' | 'ended' | 'interrupted' | 'failed';
/** repo = na pasta do repo principal; worktree = numa cópia isolada (git worktree) num branch próprio. */
export type Isolation = 'repo' | 'worktree';

export interface Activity {
  /** working = a trabalhar; needs = precisa de mim (permissão, pergunta); idle = acabou a vez, à espera. */
  state: 'working' | 'needs' | 'idle';
  event: string;
  message: string;
  at: string;
}

export interface SessionRecord {
  id: string;
  kind: SessionKind;
  title: string;
  projectId?: string;
  taskFile?: string;
  agent: string;
  profile: string;
  model?: string;
  effort?: string;
  categories: string[];
  mode: Mode;
  isolation: Isolation;
  worktree?: WorktreeRef;
  /** Branch em que estava o repo principal quando o agente arrancou lá (isolation = repo). */
  branch?: string;
  /** Sessão cuja cópia esta sessão de integração está a juntar ao repo principal. */
  integrates?: string;
  mergedAt?: string;
  worktreeRemoved?: boolean;
  /** true = o agente recebeu os hooks que dão o estado. */
  hooks?: boolean;
  agentSessionId?: string;
  resumeOf?: string;
  cwd: string;
  createdAt: string;
  endedAt?: string;
  exitCode?: number | null;
  status: SessionStatus;
  error?: string;
}

export type SessionView = SessionRecord & { activity: Activity | null; usage: Usage | null };

export interface LaunchInput {
  kind: Exclude<SessionKind, 'login'>;
  projectId: string;
  taskFile?: string;
  /** Só para kind = integrate: a sessão cuja cópia se integra. */
  integrateOf?: string;
  agent: string;
  profile: string;
  model?: string;
  effort?: string;
  categories?: string[];
  mode?: Mode;
  isolation?: Isolation;
}

interface LaunchSpec {
  title: string;
  mode: Mode;
  file: string;
  args: string[];
  verbatim: boolean;
  cwd: string;
  env: Record<string, string>;
  envRemove: string[];
  /** Língua dos avisos que o lançador escreve no terminal. */
  language: Language;
}

interface Live {
  term: pty.IPty;
  chunks: string[];
  size: number;
  clients: Set<WebSocket>;
  log: WriteStream;
}

const BUFFER_MAX = 2_000_000;
const LOG_TAIL = 1_000_000;
/** Acima disto as instruções vão num ficheiro em vez de irem pela linha de comandos. */
const SYSTEM_PROMPT_FLAG_MAX = 20000;
const HOOK = path.join(APP_DIR, 'src', 'hook.ts');
const HOOK_EVENTS = ['SessionStart', 'UserPromptSubmit', 'PostToolUse', 'Notification', 'Stop'];

const records = new Map<string, SessionRecord>();
const live = new Map<string, Live>();
const activity = new Map<string, Activity>();
const usage = new Map<string, Usage>();
/** Sessões terminadas cujos tokens já foram lidos (não mudam mais). */
const usageFinal = new Set<string>();
let poller: NodeJS.Timeout | undefined;

const sessionDir = (id: string) => path.join(paths.sessions(), id);
const samePath = (a: string, b: string) => path.resolve(a).toLowerCase() === path.resolve(b).toLowerCase();

function newId(): string {
  const d = new Date();
  const p = (n: number) => String(n).padStart(2, '0');
  return `${d.getFullYear()}${p(d.getMonth() + 1)}${p(d.getDate())}-${p(d.getHours())}${p(d.getMinutes())}${p(d.getSeconds())}-${randomUUID().slice(0, 4)}`;
}

async function save(rec: SessionRecord): Promise<void> {
  records.set(rec.id, rec);
  await writeJson(path.join(sessionDir(rec.id), 'session.json'), rec);
}

function isAlive(pid: number | undefined): boolean {
  if (!pid) return false;
  try {
    process.kill(pid, 0);
    return true;
  } catch (e) {
    return (e as NodeJS.ErrnoException).code === 'EPERM';
  }
}

function killTree(pid: number): Promise<void> {
  return new Promise((resolve) => execFile('taskkill', ['/T', '/F', '/PID', String(pid)], () => resolve()));
}

async function readLauncherPid(id: string): Promise<number | undefined> {
  try {
    return (await readJson<{ pid: number }>(path.join(sessionDir(id), 'launcher.json'))).pid;
  } catch {
    return undefined;
  }
}

async function readExit(id: string): Promise<{ exitCode?: number; error?: string; endedAt?: string } | null> {
  const f = path.join(sessionDir(id), 'exit.json');
  if (!(await exists(f))) return null;
  try {
    return await readJson(f);
  } catch {
    return null;
  }
}

// ---------------------------------------------------------------- estado

export async function loadSessions(): Promise<void> {
  records.clear();
  activity.clear();
  usage.clear();
  usageFinal.clear();
  let dirs: string[] = [];
  try {
    dirs = await readdir(paths.sessions());
  } catch {
    /* ainda não há sessões */
  }
  for (const id of dirs) {
    try {
      const rec = await readJson<SessionRecord>(path.join(sessionDir(id), 'session.json'));
      rec.isolation ??= 'repo';
      records.set(rec.id, rec);
    } catch {
      /* pasta incompleta: ignorar */
    }
  }
  // Sessões do browser que estavam a correr quando o servidor parou: o terminal já não existe.
  for (const rec of records.values()) {
    if (rec.status !== 'running' || rec.mode !== 'browser' || live.has(rec.id)) continue;
    const pid = await readLauncherPid(rec.id);
    if (isAlive(pid)) await killTree(pid!);
    rec.status = 'interrupted';
    rec.endedAt ??= new Date().toISOString();
    await save(rec);
  }
  await poll();
  poller ??= setInterval(() => void poll(), 2000);
  poller.unref();
}

export function stopPolling(): void {
  if (poller) clearInterval(poller);
  poller = undefined;
}

async function readActivity(id: string): Promise<Activity | null> {
  try {
    return await readJson<Activity>(path.join(sessionDir(id), 'activity.json'));
  } catch {
    return null;
  }
}

async function writeActivity(id: string, a: Activity): Promise<void> {
  activity.set(id, a);
  await writeFile(path.join(sessionDir(id), 'activity.json'), JSON.stringify(a));
}

/** Lê o estado escrito pelos hooks e vê se as janelas externas já terminaram (elas não avisam o servidor). */
async function refreshUsage(rec: SessionRecord): Promise<void> {
  if (!rec.agentSessionId || usageFinal.has(rec.id)) return;
  if (rec.status !== 'running') usageFinal.add(rec.id);
  try {
    const agent = await getAgent(rec.agent);
    if (agent.usage !== 'claude-transcript') return;
    const profile = agent.profiles[rec.profile];
    const u = await claudeSessionUsage(profile ? profileConfigDir(profile) : null, rec.cwd, rec.agentSessionId);
    if (u) usage.set(rec.id, u);
  } catch {
    /* agente ou perfil removidos, ficheiro ilegível: fica sem contagem */
  }
}

async function poll(): Promise<void> {
  for (const rec of records.values()) {
    await refreshUsage(rec);
    if (rec.status !== 'running') {
      activity.delete(rec.id);
      continue;
    }
    if (rec.hooks) {
      const a = await readActivity(rec.id);
      if (a) activity.set(rec.id, a);
    }
    if (rec.mode !== 'external') continue;
    const exit = await readExit(rec.id);
    if (exit) {
      rec.status = exit.error ? 'failed' : 'ended';
      rec.exitCode = exit.exitCode ?? null;
      rec.error = exit.error;
      rec.endedAt = exit.endedAt ?? new Date().toISOString();
      await save(rec);
      continue;
    }
    const pid = await readLauncherPid(rec.id);
    const age = Date.now() - Date.parse(rec.createdAt);
    if (pid === undefined) {
      if (age > 30000) {
        rec.status = 'failed';
        rec.error = tr('The external window did not start.', 'A janela externa não chegou a arrancar.');
        rec.endedAt = new Date().toISOString();
        await save(rec);
      }
    } else if (!isAlive(pid)) {
      rec.status = 'ended';
      rec.exitCode = null;
      rec.endedAt = new Date().toISOString();
      await save(rec);
    }
  }
}

const view = (rec: SessionRecord): SessionView => ({
  ...rec,
  activity: rec.status === 'running' ? (activity.get(rec.id) ?? null) : null,
  usage: usage.get(rec.id) ?? null,
});

export function listSessions(): SessionView[] {
  return [...records.values()].sort((a, b) => b.createdAt.localeCompare(a.createdAt)).map(view);
}

function getRecord(id: string): SessionRecord {
  const rec = records.get(id);
  if (!rec) throw new HttpError(404, tr(`Session not found: ${id}`, `Sessão não encontrada: ${id}`));
  return rec;
}

export function getSession(id: string): SessionView {
  return view(getRecord(id));
}

export function runningFor(projectId: string): SessionRecord[] {
  return [...records.values()].filter((s) => s.status === 'running' && s.kind !== 'login' && s.projectId === projectId);
}

/** Sessões a correr nesta pasta. Podem ser várias: partilham os ficheiros e o branch. */
export function sessionsInFolder(folder: string): SessionRecord[] {
  return [...records.values()].filter((s) => s.status === 'running' && s.kind !== 'login' && samePath(s.cwd, folder));
}

export function sessionInFolder(folder: string): SessionRecord | undefined {
  return sessionsInFolder(folder)[0];
}

// ---------------------------------------------------------------- atribuições

export interface Assignment {
  agent: string;
  profile: string;
  model?: string;
  effort?: string;
  categories: string[];
  mode: Mode;
}

export async function getAssignment(projectId: string, taskFile: string): Promise<Assignment | null> {
  try {
    const all = await readJson<Record<string, Assignment>>(paths.assignments());
    return all[`${projectId}/${taskFile}`] ?? null;
  } catch {
    return null;
  }
}

async function setAssignment(projectId: string, taskFile: string, a: Assignment): Promise<void> {
  let all: Record<string, Assignment> = {};
  if (await exists(paths.assignments())) all = await readJson(paths.assignments());
  all[`${projectId}/${taskFile}`] = a;
  await writeJson(paths.assignments(), all);
}

// ---------------------------------------------------------------- preparar

interface Prepared {
  record: SessionRecord;
  spec: LaunchSpec;
  files: Record<string, string>;
  systemPrompt: string;
  systemPromptParts: string[];
  instructionsInFile: boolean;
  firstMessage: string;
  command: string;
}

async function resolveAgent(agentId: string, profileId: string): Promise<{ agent: AgentDef; env: Record<string, string>; configDir: string | null }> {
  const agent = await getAgent(agentId);
  const profile = agent.profiles[profileId];
  if (!profile) throw new HttpError(400, tr(`Unknown profile: ${agentId} / ${profileId}`, `Perfil desconhecido: ${agentId} / ${profileId}`));
  const configDir = profileConfigDir(profile);
  const env: Record<string, string> = {};
  if (configDir) {
    if (!agent.configDirEnv) throw new HttpError(400, tr(`${agent.label} has no configured way of separating accounts.`, `O ${agent.label} não tem forma configurada de separar contas.`));
    env[agent.configDirEnv] = configDir;
  }
  return { agent, env, configDir };
}

function checkValue(name: string, v: string | undefined): string | undefined {
  if (v === undefined || v === '') return undefined;
  if (typeof v !== 'string' || v.length > 100 || /[\r\n"]/.test(v)) throw new HttpError(400, tr(`Invalid ${name}`, `${name} inválido`));
  return v.trim();
}

const fwd = (p: string) => p.replace(/\\/g, '/');

/**
 * Definições a passar ao agente (--settings): as do projecto (projects\<X>\settings.json) e,
 * no Claude Code, os hooks que escrevem o estado em activity.json.
 */
async function agentSettings(agent: AgentDef, projectId: string | undefined, dir: string): Promise<{ path?: string; content?: string }> {
  const projFile = projectId ? path.join(paths.projects(), projectId, 'settings.json') : null;
  const hasProj = projFile ? await exists(projFile) : false;
  if (!agent.activityHooks) return hasProj ? { path: projFile! } : {};
  const base: { hooks?: Record<string, unknown[]>; [k: string]: unknown } = hasProj ? await readJson(projFile!) : {};
  const command = `"${fwd(process.execPath)}" "${fwd(HOOK)}" "${fwd(dir)}"`;
  const ours = { hooks: [{ type: 'command', command, timeout: 10 }] };
  base.hooks ??= {};
  for (const ev of HOOK_EVENTS) {
    base.hooks[ev] = [...(base.hooks[ev] ?? []), ev === 'PostToolUse' ? { matcher: '*', ...ours } : ours];
  }
  // Os commits e os PR não levam Co-Authored-By nem outra referência à ferramenta.
  base.attribution = { commit: '', pr: '' };
  return { path: path.join(dir, 'agent-settings.json'), content: JSON.stringify(base, null, 2) + '\n' };
}

async function projectMcp(projectId: string | undefined): Promise<string | undefined> {
  if (!projectId) return undefined;
  const f = path.join(paths.projects(), projectId, 'mcp.json');
  return (await exists(f)) ? f : undefined;
}

const notInstalled = (agent: AgentDef) =>
  tr(`${agent.label} is not installed ("${agent.command}" was not found in PATH).`, `O ${agent.label} não está instalado (não encontrei "${agent.command}" no PATH).`);

function finalizeSpawn(agent: AgentDef, args: string[]): { file: string; args: string[]; verbatim: boolean } {
  const resolved = resolveExecutable(agent.command);
  if (!resolved) throw new HttpError(400, notInstalled(agent));
  const spawnSpec = buildSpawn(resolved, args);
  if (commandLineLength(spawnSpec) > COMMAND_LINE_LIMIT) {
    throw new HttpError(400, tr('The command line exceeds the Windows limit. Shorten the instructions.', 'A linha de comandos passa o limite do Windows. Reduza as instruções.'));
  }
  return spawnSpec;
}

const worktreeRoot = (settings: Settings, projectId: string) => path.join(settings.devRoot, '.worktrees', projectId);

/**
 * Monta tudo o que é preciso para lançar. Com create = false (pré-visualização) não cria a cópia isolada:
 * mostra onde ela ficaria.
 */
export async function prepareLaunch(input: LaunchInput, create = false): Promise<Prepared> {
  const settings = await loadSettings();
  const project: ProjectDef = await loadProject(input.projectId);
  if (!(await exists(project.repoPath))) throw new HttpError(400, tr(`The repository folder does not exist: ${project.repoPath}`, `A pasta do repo não existe: ${project.repoPath}`));
  const { agent, env } = await resolveAgent(input.agent, input.profile);
  if (!resolveExecutable(agent.command)) throw new HttpError(400, notInstalled(agent));
  const model = checkValue(tr('model', 'Modelo'), input.model);
  const effort = checkValue('Effort', input.effort);
  const categories = Array.isArray(input.categories) ? input.categories : project.defaultCategories;
  const mode: Mode = input.mode === 'external' ? 'external' : input.mode === 'browser' ? 'browser' : settings.defaultMode;
  const id = newId();
  const dir = sessionDir(id);
  const docsDir = await resolveDocsDir(settings, project);
  const docsPath = path.join(project.repoPath, docsDir);

  // O que se vai fazer
  let taskTitle: string | undefined;
  let integrates: SessionRecord | undefined;
  if (input.kind === 'task' || input.kind === 'detail') {
    if (!input.taskFile) throw new HttpError(400, tr('The task is missing', 'Falta a task'));
    const task = await readTask(docsPath, input.taskFile);
    if (input.kind === 'task' && task.status === LAUNCHABLE_BLOCKED_STATUS) {
      throw new HttpError(
        400,
        tr(
          'This task is still "por-detalhar": it must be detailed and changed to "pronta" before it can be assigned.',
          'Esta task ainda está "por-detalhar": tem de ser detalhada e passar a "pronta" antes de ser atribuída.',
        ),
      );
    }
    taskTitle = task.id ? `${task.id} ${task.title}` : task.title;
  } else if (input.kind === 'integrate') {
    integrates = getRecord(input.integrateOf ?? '');
    if (!integrates.worktree || integrates.worktreeRemoved) throw new HttpError(400, tr('That session has no isolated copy to integrate.', 'Essa sessão não tem cópia isolada para integrar.'));
    if (integrates.status === 'running') {
      throw new HttpError(
        409,
        tr(
          'The agent of that copy is still working. Wait for it to finish (or stop it) before integrating.',
          'O agente dessa cópia ainda está a trabalhar. Espere que termine (ou termine-o) antes de integrar.',
        ),
      );
    }
  }

  // Onde
  // Integrar e organizar são sempre no repo principal (organizar mexe em ficheiros que não estão no git, como .claude).
  // Por omissão todos os agentes vão para o repo principal, no branch em que ele estiver, mesmo que já lá haja outros.
  // A cópia isolada (branch próprio) é só quando se escolhe.
  const isolation: Isolation = input.kind === 'integrate' || input.kind === 'organize' ? 'repo' : (input.isolation ?? 'repo');
  let worktree: WorktreeRef | undefined;
  if (isolation === 'worktree') {
    const label = input.kind === 'task' ? input.taskFile! : input.kind === 'detail' ? `detail-${input.taskFile}` : `free-${id.slice(9, 15)}`;
    if (create) worktree = await createWorktree(project.repoPath, worktreeRoot(settings, project.id), label);
    else {
      const slug = slugify(label);
      worktree = { repoPath: project.repoPath, path: path.join(worktreeRoot(settings, project.id), slug), branch: `orch/${slug}`, base: '', baseBranch: tr('(current branch)', '(branch actual)') };
    }
  }
  const cwd = worktree?.path ?? project.repoPath;
  const mainBranch = isolation === 'repo' ? (await repoStatus(project.repoPath)).branch || undefined : undefined;
  const sharedWith = isolation === 'repo' ? sessionsInFolder(project.repoPath).map((s) => s.title.replace(/^[^·]+· /, '')) : [];

  // O que se envia
  const projectConfigDir = path.join(paths.projects(), project.id);
  const promptMode = input.kind === 'detail' || input.kind === 'organize' ? input.kind : undefined;
  const sp = await buildSystemPrompt(
    categories,
    project.id,
    promptMode,
    {
      projectRules: path.join(projectConfigDir, 'rules.md'),
      globalProposals: path.join(projectConfigDir, 'para-global.md'),
    },
    // Organizar escreve na pasta normal (a primeira das docsDirs), mesmo que os documentos estejam hoje noutra.
    input.kind === 'organize' ? { dir: project.docsDir ?? settings.docsDirs[0] ?? '', currentDir: docsDir } : { dir: docsDir },
  );
  const instructionsInFile = agent.systemPrompt !== 'flag' || sp.text.length > SYSTEM_PROMPT_FLAG_MAX;
  const instructionsFile = path.join(dir, 'instrucoes.md');
  const firstMessage = buildFirstMessage({
    kind: input.kind,
    taskFile: input.taskFile,
    taskTitle,
    hasContext: await exists(path.join(docsPath, 'CONTEXT.md')),
    docsDir,
    instructionsFile: instructionsInFile && sp.text ? instructionsFile : undefined,
    worktree: worktree ? { branch: worktree.branch, baseBranch: worktree.baseBranch } : undefined,
    sharedWith,
    integrate: integrates?.worktree ? { branch: integrates.worktree.branch, baseBranch: integrates.worktree.baseBranch } : undefined,
  });
  const agentSessionId = agent.sessionId === 'preset' ? randomUUID() : undefined;
  const title =
    input.kind === 'task'
      ? `${project.name} · ${taskTitle}`
      : input.kind === 'detail'
        ? `${project.name} · ${tr('detail', 'detalhar')} ${taskTitle}`
        : input.kind === 'organize'
          ? `${project.name} · ${tr('organise the project', 'organizar o projecto')}`
          : input.kind === 'integrate'
            ? `${project.name} · ${tr('integrate', 'integrar')} ${integrates!.worktree!.branch}`
        : `${project.name} · ${tr('free session', 'sessão livre')}${worktree ? ` (${worktree.branch})` : ''}`;
  const settingsFile = await agentSettings(agent, project.id, dir);

  const args = fillTemplate(agent.args.launch, {
    sessionId: agentSessionId,
    name: title,
    model,
    effort,
    systemPrompt: instructionsInFile ? undefined : sp.text,
    firstMessage,
    instructionsDir: instructionsInFile ? dir : undefined,
    mcpConfig: await projectMcp(project.id),
    settings: settingsFile.path,
    extraDir: input.kind === 'organize' ? projectConfigDir : undefined,
  });
  const spawnSpec = finalizeSpawn(agent, args);

  const files: Record<string, string> = {};
  if (sp.text) files['instrucoes.md'] = sp.text + '\n';
  if (settingsFile.content) files['agent-settings.json'] = settingsFile.content;

  const record: SessionRecord = {
    id,
    kind: input.kind,
    title,
    projectId: project.id,
    taskFile: input.taskFile,
    agent: input.agent,
    profile: input.profile,
    model,
    effort,
    categories,
    mode,
    isolation,
    worktree,
    branch: mainBranch,
    integrates: integrates?.id,
    hooks: !!agent.activityHooks,
    agentSessionId,
    cwd,
    createdAt: new Date().toISOString(),
    status: 'running',
  };
  const spec: LaunchSpec = { title, mode, ...spawnSpec, cwd, env, envRemove: settings.envRemove, language: getLanguage() };
  return { record, spec, files, systemPrompt: sp.text, systemPromptParts: sp.parts, instructionsInFile, firstMessage, command: previewCommand(spawnSpec) };
}

// ---------------------------------------------------------------- lançar

async function start(record: SessionRecord, spec: LaunchSpec, files: Record<string, string> = {}): Promise<SessionView> {
  const dir = sessionDir(record.id);
  await mkdir(dir, { recursive: true });
  for (const [name, content] of Object.entries(files)) await writeFile(path.join(dir, name), content, 'utf8');
  await writeJson(path.join(dir, 'spec.json'), spec);
  await save(record);
  try {
    if (spec.mode === 'browser') startPty(record, spec);
    else startExternal(record, spec);
  } catch (e) {
    record.status = 'failed';
    record.error = (e as Error).message;
    record.endedAt = new Date().toISOString();
    await save(record);
    throw new HttpError(500, tr(`Could not start the terminal: ${record.error}`, `Não consegui lançar o terminal: ${record.error}`));
  }
  return view(record);
}

export async function launch(input: LaunchInput): Promise<SessionView> {
  const p = await prepareLaunch(input, true);
  const rec = await start(p.record, p.spec, p.files);
  if (input.kind === 'task' && input.taskFile) {
    await setAssignment(input.projectId, input.taskFile, {
      agent: rec.agent,
      profile: rec.profile,
      model: rec.model,
      effort: rec.effort,
      categories: rec.categories,
      mode: rec.mode,
    });
  }
  return rec;
}

export async function resume(id: string, mode?: Mode): Promise<SessionView> {
  const prev = getRecord(id);
  if (prev.status === 'running') throw new HttpError(409, tr('This session is still running.', 'Esta sessão ainda está a correr.'));
  if (prev.kind === 'login') throw new HttpError(400, tr('Login sessions cannot be resumed.', 'Sessões de login não se retomam.'));
  if (prev.worktreeRemoved || !(await exists(prev.cwd))) throw new HttpError(400, tr(`The folder of this session no longer exists: ${prev.cwd}`, `A pasta desta sessão já não existe: ${prev.cwd}`));
  const settings = await loadSettings();
  const { agent, env } = await resolveAgent(prev.agent, prev.profile);
  if (agent.sessionId === 'preset' && !prev.agentSessionId) throw new HttpError(400, tr('This session has no agent ID to resume.', 'Esta sessão não tem ID do agente para retomar.'));
  const newIdValue = newId();
  const dir = sessionDir(newIdValue);
  const settingsFile = await agentSettings(agent, prev.projectId, dir);
  const args = fillTemplate(agent.args.resume, {
    sessionId: prev.agentSessionId,
    model: prev.model,
    effort: prev.effort,
    mcpConfig: await projectMcp(prev.projectId),
    settings: settingsFile.path,
    extraDir: prev.kind === 'organize' && prev.projectId ? path.join(paths.projects(), prev.projectId) : undefined,
  });
  const spawnSpec = finalizeSpawn(agent, args);
  const m: Mode = mode ?? prev.mode;
  const title = prev.title.replace(/ \((retomada|resumed)\)$/, '') + tr(' (resumed)', ' (retomada)');
  const record: SessionRecord = {
    ...prev,
    id: newIdValue,
    title,
    mode: m,
    hooks: !!agent.activityHooks,
    resumeOf: prev.id,
    createdAt: new Date().toISOString(),
    endedAt: undefined,
    exitCode: undefined,
    error: undefined,
    status: 'running',
  };
  return start(record, { title, mode: m, ...spawnSpec, cwd: prev.cwd, env, envRemove: settings.envRemove, language: getLanguage() }, settingsFile.content ? { 'agent-settings.json': settingsFile.content } : {});
}

export async function login(agentId: string, profileId: string, mode?: Mode): Promise<SessionView> {
  const settings = await loadSettings();
  const { agent, env, configDir } = await resolveAgent(agentId, profileId);
  if (configDir) await mkdir(configDir, { recursive: true });
  const spawnSpec = finalizeSpawn(agent, fillTemplate(agent.args.login, {}));
  const m: Mode = mode ?? settings.defaultMode;
  const title = `Login · ${agent.label} / ${agent.profiles[profileId].label}`;
  const record: SessionRecord = {
    id: newId(),
    kind: 'login',
    title,
    agent: agentId,
    profile: profileId,
    categories: [],
    mode: m,
    isolation: 'repo',
    cwd: paths.root(),
    createdAt: new Date().toISOString(),
    status: 'running',
  };
  return start(record, { title, mode: m, ...spawnSpec, cwd: paths.root(), env, envRemove: settings.envRemove, language: getLanguage() });
}

export async function stop(id: string): Promise<SessionView> {
  const rec = getRecord(id);
  if (rec.status !== 'running') return view(rec);
  const l = live.get(id);
  if (l) {
    // taskkill /T apanha o lançador e o agente; o node-pty dá pela saída sozinho.
    // (O kill() do node-pty só mata o lançador quando não consegue listar a consola.)
    await killTree(l.term.pid);
    setTimeout(() => {
      if (live.get(id) === l) {
        try {
          l.term.kill();
        } catch {
          /* já tinha terminado */
        }
      }
    }, 3000).unref();
  } else {
    const pid = await readLauncherPid(id);
    if (pid) await killTree(pid);
    rec.status = 'ended';
    rec.exitCode = null;
    rec.endedAt = new Date().toISOString();
    await save(rec);
  }
  return view(rec);
}

// ---------------------------------------------------------------- cópias isoladas

function worktreeOf(id: string): { rec: SessionRecord; wt: WorktreeRef } {
  const rec = getRecord(id);
  if (!rec.worktree) throw new HttpError(400, tr('This session did not work in an isolated copy.', 'Esta sessão não trabalhou numa cópia isolada.'));
  return { rec, wt: rec.worktree };
}

export async function getWorktreeInfo(id: string): Promise<WorktreeInfo & { branch: string; baseBranch: string; path: string; mainBusy: string | null }> {
  const { rec, wt } = worktreeOf(id);
  if (rec.worktreeRemoved) {
    return { exists: false, commits: [], diffStat: '', uncommitted: [], mainBranch: null, mainChanges: 0, merged: !!rec.mergedAt, branch: wt.branch, baseBranch: wt.baseBranch, path: wt.path, mainBusy: null };
  }
  const info = await worktreeInfo(wt);
  return { ...info, branch: wt.branch, baseBranch: wt.baseBranch, path: wt.path, mainBusy: sessionInFolder(wt.repoPath)?.title ?? null };
}

export async function mergeSession(id: string): Promise<{ output: string }> {
  const { rec, wt } = worktreeOf(id);
  if (rec.status === 'running') throw new HttpError(409, tr('The agent of this copy is still working.', 'O agente desta cópia ainda está a trabalhar.'));
  const output = await mergeWorktree(wt);
  rec.mergedAt = new Date().toISOString();
  await save(rec);
  return { output };
}

export async function removeSessionWorktree(id: string, force: boolean): Promise<SessionView> {
  const { rec, wt } = worktreeOf(id);
  if (rec.worktreeRemoved) return view(rec);
  const busy = sessionInFolder(wt.path);
  if (busy) throw new HttpError(409, tr(`An agent is working in this copy (${busy.title}).`, `Há um agente a trabalhar nesta cópia (${busy.title}).`));
  await removeWorktree(wt, force);
  rec.worktreeRemoved = true;
  await save(rec);
  return view(rec);
}

// ---------------------------------------------------------------- terminais

function cleanEnv(remove: string[]): Record<string, string> {
  const drop = new Set(remove.map((k) => k.toLowerCase()));
  const out: Record<string, string> = {};
  for (const [k, v] of Object.entries(process.env)) if (v !== undefined && !drop.has(k.toLowerCase())) out[k] = v;
  return out;
}

/**
 * Diálogo de confiança do Claude Code numa pasta nova. Aparece antes de qualquer hook, por isso só se vê no terminal.
 * A comparação ignora os espaços porque o terminal pode trocá-los por movimentos do cursor.
 */
const TRUST_PROMPT = 'Yes,Itrustthisfolder';
const trustMessage = () =>
  tr(
    'New folder: Claude Code asks whether it is trusted. Select "Yes" with the down arrow and press Enter ("No" closes the session).',
    'Pasta nova: o Claude Code pergunta se confia nela. Escolha "Yes" com a seta para baixo e carregue em Enter ("No" fecha a sessão).',
  );
const TRUST_TAIL = 8000;

function hasTrustPrompt(terminalText: string): boolean {
  return terminalText
    .replace(/\x1b\][^\x07\x1b]*(?:\x07|\x1b\\)/g, '')
    .replace(/\x1b\[[0-9;?]*[ -/]*[@-~]/g, '')
    .replace(/\s+/g, '')
    .includes(TRUST_PROMPT);
}

function startPty(record: SessionRecord, spec: LaunchSpec): void {
  const dir = sessionDir(record.id);
  const term = pty.spawn(process.execPath, [LAUNCHER, dir], {
    name: 'xterm-256color',
    cols: 120,
    rows: 30,
    cwd: spec.cwd,
    env: { ...cleanEnv(spec.envRemove), ...spec.env },
  });
  const l: Live = { term, chunks: [], size: 0, clients: new Set(), log: createWriteStream(path.join(dir, 'output.log'), { flags: 'a' }) };
  live.set(record.id, l);
  let startupTail = '';

  term.onData((data) => {
    // Só antes do primeiro estado: depois disso, o mesmo texto pode ser apenas algo que o agente mostrou.
    if (record.hooks && !activity.has(record.id)) {
      startupTail = (startupTail + data).slice(-TRUST_TAIL);
      if (hasTrustPrompt(startupTail)) {
        void writeActivity(record.id, { state: 'needs', event: 'trust', message: trustMessage(), at: new Date().toISOString() }).catch(() => {});
      }
    }
    l.chunks.push(data);
    l.size += data.length;
    while (l.size > BUFFER_MAX && l.chunks.length > 1) l.size -= l.chunks.shift()!.length;
    l.log.write(data);
    const msg = JSON.stringify({ t: 'd', d: data });
    for (const ws of l.clients) if (ws.readyState === 1) ws.send(msg);
  });

  term.onExit(({ exitCode }) => {
    void (async () => {
      live.delete(record.id);
      activity.delete(record.id);
      l.log.end();
      const exit = await readExit(record.id);
      record.status = exit?.error ? 'failed' : 'ended';
      record.exitCode = exit?.exitCode ?? exitCode;
      record.error = exit?.error;
      record.endedAt = new Date().toISOString();
      await save(record);
      const msg = JSON.stringify({ t: 'exit', code: record.exitCode, status: record.status });
      for (const ws of l.clients) if (ws.readyState === 1) ws.send(msg);
    })();
  });
}

function startExternal(record: SessionRecord, spec: LaunchSpec): void {
  const bad = /["%&|<>^\r\n]/;
  for (const p of [spec.cwd, process.execPath, LAUNCHER, sessionDir(record.id)]) {
    if (bad.test(p)) throw new Error(tr(`Path with characters that cmd.exe does not accept: ${p}`, `Caminho com caracteres que o cmd.exe não aceita: ${p}`));
  }
  const title = spec.title.replace(/["%&|<>^\r\n]/g, ' ');
  // start abre uma consola nova; o lançador recebe o ambiente limpo e completa-o.
  const line = `start "${title}" /D "${spec.cwd}" "${process.execPath}" "${LAUNCHER}" "${sessionDir(record.id)}"`;
  const child = cpSpawn('cmd.exe', ['/d', '/s', '/c', `"${line}"`], {
    windowsVerbatimArguments: true,
    detached: true,
    stdio: 'ignore',
    env: { ...cleanEnv(spec.envRemove), ...spec.env },
  });
  child.unref();
}

export async function attach(id: string, ws: WebSocket): Promise<void> {
  const rec = records.get(id);
  if (!rec) {
    ws.close(4404, tr('Session not found', 'Sessão não encontrada'));
    return;
  }
  const l = live.get(id);
  if (l) {
    ws.send(JSON.stringify({ t: 'd', d: l.chunks.join('') }));
    l.clients.add(ws);
    ws.on('message', (raw) => {
      let msg: { t?: string; d?: unknown; c?: unknown; r?: unknown };
      try {
        msg = JSON.parse(String(raw));
      } catch {
        return;
      }
      if (msg.t === 'i' && typeof msg.d === 'string') {
        l.term.write(msg.d);
        // Respondi ao que o agente pedia (ex.: uma permissão): volta a "a trabalhar" até o próximo hook dizer o contrário.
        if (msg.d.includes('\r') && activity.get(id)?.state === 'needs') {
          void writeActivity(id, { state: 'working', event: 'input', message: '', at: new Date().toISOString() }).catch(() => {});
        }
      } else if (msg.t === 'r') {
        const c = Number(msg.c);
        const r = Number(msg.r);
        if (Number.isInteger(c) && Number.isInteger(r) && c >= 10 && c <= 500 && r >= 3 && r <= 300) {
          try {
            l.term.resize(c, r);
          } catch {
            /* o processo pode ter acabado entretanto */
          }
        }
      }
    });
    ws.on('close', () => l.clients.delete(ws));
    return;
  }
  // Sessão sem terminal vivo: mostra o fim do log, só para leitura.
  if (rec.mode === 'browser') ws.send(JSON.stringify({ t: 'd', d: await readLogTail(id) }));
  ws.send(JSON.stringify({ t: 'exit', code: rec.exitCode ?? null, status: rec.status }));
}

async function readLogTail(id: string): Promise<string> {
  const file = path.join(sessionDir(id), 'output.log');
  if (!(await exists(file))) return '';
  const fh = await open(file, 'r');
  try {
    const { size } = await fh.stat();
    const startAt = Math.max(0, size - LOG_TAIL);
    const buf = Buffer.alloc(size - startAt);
    await fh.read(buf, 0, buf.length, startAt);
    return buf.toString('utf8');
  } finally {
    await fh.close();
  }
}

export async function readInstructions(id: string): Promise<string> {
  getRecord(id);
  try {
    return await readFile(path.join(sessionDir(id), 'instrucoes.md'), 'utf8');
  } catch {
    return '';
  }
}

export function isValidSessionId(id: string): boolean {
  return isSafeName(id) && /^\d{8}-\d{6}-[0-9a-f]{4}$/.test(id);
}
