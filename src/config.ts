import { cp, readFile, writeFile, readdir, mkdir, stat } from 'node:fs/promises';
import path from 'node:path';
import { APP_DIR, paths } from './paths.ts';
import { DEFAULT_LANGUAGE, isLanguage, setLanguage, tr, type Language } from './i18n.ts';

export type Mode = 'browser' | 'external';

export interface Settings {
  port: number;
  devRoot: string;
  defaultMode: Mode;
  /** Variáveis de ambiente que não passam para os agentes (ex.: as da sessão do Claude que lançou o servidor). */
  envRemove: string[];
  /**
   * Pastas do repo onde se procuram o CONTEXT.md, o ROADMAP.md e as tasks, por ordem ("" = raiz).
   * Num repo que ainda não tem nenhum, é a primeira que conta: é para lá que o Organizar os escreve.
   */
  docsDirs: string[];
  /** Tasks por página na lista de tasks do projecto. */
  tasksPerPage: number;
  /** Língua da interface e das mensagens do servidor. */
  language: Language;
}

export interface Profile {
  label: string;
  /** null = a pasta de configuração por omissão do agente (o login que já existe). Relativo = dentro do Orchestrator. */
  configDir?: string | null;
}

export interface AgentDef {
  label: string;
  command: string;
  configDirEnv?: string | null;
  models: string[];
  efforts: string[];
  /** flag = vai numa opção do CLI; firstMessage = fica num ficheiro que a primeira mensagem manda ler. */
  systemPrompt: 'flag' | 'firstMessage';
  /** preset = o Orchestrator escolhe o ID da sessão; none = o CLI não o permite. */
  sessionId: 'preset' | 'none';
  notes?: string;
  /** true = o Claude Code recebe hooks que escrevem o estado (a trabalhar / precisa de mim / à espera). */
  activityHooks?: boolean;
  /** De onde se lêem os tokens gastos: claude-transcript = ficheiros de conversa do Claude Code. */
  usage?: 'claude-transcript';
  /**
   * Para agentes sem comando de conta em JSON: um comando de texto que lista os modelos ("id<tab>nome")
   * e diz se há login. O email, se o agente o escrever num log, lê-se daí (caminho relativo à pasta do utilizador).
   */
  probe?: { args: string[]; notLoggedIn: string; emailLog?: string; emailPattern?: string };
  /** status = comando que devolve em JSON a conta com que o perfil está ligado. */
  args: { launch: string[][]; resume: string[][]; login: string[][]; status?: string[][] };
  profiles: Record<string, Profile>;
  /** Perfil escolhido como predefinido: aparece em primeiro e vem já seleccionado. */
  defaultProfile?: string;
}

export interface AgentsFile {
  agents: Record<string, AgentDef>;
}

export interface ProjectDef {
  id: string;
  name: string;
  repoPath: string;
  defaultCategories: string[];
  defaultAgent?: string | null;
  defaultProfile?: string | null;
  /** Arquivado: sai da barra lateral e do Início (continua registado e acessível). */
  archived?: boolean;
  /** Pasta do repo com o CONTEXT.md, o ROADMAP.md e as tasks ("" = raiz). Sem ela, a app procura nas docsDirs do settings.json. */
  docsDir?: string;
}

export class HttpError extends Error {
  status: number;
  constructor(status: number, message: string) {
    super(message);
    this.status = status;
  }
}

export async function readJson<T>(file: string): Promise<T> {
  let text: string;
  try {
    text = await readFile(file, 'utf8');
  } catch {
    throw new HttpError(500, tr(`Could not read ${file}`, `Não consegui ler ${file}`));
  }
  try {
    return JSON.parse(text.replace(/^\uFEFF/, '')) as T;
  } catch (e) {
    throw new HttpError(500, tr(`Invalid JSON in ${file}: ${(e as Error).message}`, `JSON inválido em ${file}: ${(e as Error).message}`));
  }
}

export async function writeJson(file: string, data: unknown): Promise<void> {
  await mkdir(path.dirname(file), { recursive: true });
  await writeFile(file, JSON.stringify(data, null, 2) + '\n', 'utf8');
}

export async function exists(p: string): Promise<boolean> {
  try {
    await stat(p);
    return true;
  } catch {
    return false;
  }
}

/** Nomes de pastas aceites como ID de projecto, perfil ou ficheiro (sem caminhos nem caracteres de shell). */
export function isSafeName(s: unknown): s is string {
  return typeof s === 'string' && s.length > 0 && s.length <= 100 && /^[\p{L}\p{N} ._-]+$/u.test(s) && s !== '.' && s !== '..';
}

/** Pasta, no código, com os ficheiros de exemplo dos dados locais (que não estão no git). */
export const EXAMPLES_DIR = path.join(APP_DIR, 'examples');
/** Dados locais criados a partir de examples/ quando faltam. Os que já existem nunca são alterados. */
const DATA_FROM_EXAMPLES = ['settings.json', 'agents.json', 'global'];

/**
 * Cria os dados locais que faltarem (settings.json, agents.json, global/ e projects/) a partir de examples/.
 * Devolve o que criou, para o arranque o mostrar.
 */
export async function ensureDataFiles(examplesDir = EXAMPLES_DIR): Promise<string[]> {
  const created: string[] = [];
  for (const name of DATA_FROM_EXAMPLES) {
    const target = path.join(paths.root(), name);
    if (await exists(target)) continue;
    await cp(path.join(examplesDir, name), target, { recursive: true, errorOnExist: true, force: false });
    created.push(name);
  }
  if (!(await exists(paths.projects()))) {
    await mkdir(paths.projects(), { recursive: true });
    created.push('projects');
  }
  return created;
}

export async function loadSettings(): Promise<Settings> {
  const s = await readJson<Partial<Settings>>(paths.settings());
  const settings: Settings = {
    port: Number(process.env.ORCH_PORT ?? s.port ?? 4317),
    // Sem devRoot, a pasta onde está o próprio Orchestrator (os projectos costumam estar ao lado dele).
    devRoot: s.devRoot ?? path.dirname(APP_DIR),
    defaultMode: s.defaultMode === 'external' ? 'external' : 'browser',
    envRemove: s.envRemove ?? [],
    docsDirs: Array.isArray(s.docsDirs) ? s.docsDirs.filter(isDocsDir) : ['docs', ''],
    tasksPerPage: Number.isInteger(s.tasksPerPage) && s.tasksPerPage! > 0 ? s.tasksPerPage! : 20,
    language: isLanguage(s.language) ? s.language : DEFAULT_LANGUAGE,
  };
  // As mensagens seguem sempre o settings.json (também quando é alterado à mão).
  setLanguage(settings.language);
  return settings;
}

/** Muda a língua no settings.json, sem mexer nos outros campos. */
export async function saveLanguage(language: Language): Promise<void> {
  const raw = await readJson<Record<string, unknown>>(paths.settings());
  await writeJson(paths.settings(), { ...raw, language });
  setLanguage(language);
}

/** Pasta relativa dentro do repo ("" = raiz), sem subir de nível nem caminhos absolutos. */
export function isDocsDir(d: unknown): d is string {
  return typeof d === 'string' && (d === '' || d.split('/').every(isSafeName));
}

async function hasProjectDocs(dir: string): Promise<boolean> {
  for (const name of ['CONTEXT.md', 'ROADMAP.md', 'tasks']) if (await exists(path.join(dir, name))) return true;
  return false;
}

/**
 * Pasta dos documentos do projecto ("" = raiz): a do project.json; senão a primeira das docsDirs onde
 * já haja CONTEXT.md, ROADMAP.md ou tasks; senão a primeira das docsDirs.
 * Procura sempre de novo (não guarda), para continuar a dar certo quando os documentos mudam de pasta.
 */
export async function resolveDocsDir(settings: Settings, project: ProjectDef): Promise<string> {
  if (project.docsDir !== undefined) return project.docsDir;
  for (const d of settings.docsDirs) if (await hasProjectDocs(path.join(project.repoPath, d))) return d;
  return settings.docsDirs[0] ?? '';
}

export async function loadAgents(): Promise<AgentsFile> {
  return readJson<AgentsFile>(paths.agents());
}

export async function saveAgents(data: AgentsFile): Promise<void> {
  await writeJson(paths.agents(), data);
}

export async function getAgent(agentId: string): Promise<AgentDef> {
  const { agents } = await loadAgents();
  const a = agents[agentId];
  if (!a) throw new HttpError(400, tr(`Unknown agent: ${agentId}`, `Agente desconhecido: ${agentId}`));
  return a;
}

/** O perfil predefinido, se existir (o perfil pode ter sido retirado do agents.json à mão). */
export function agentDefaultProfile(agent: AgentDef): string | null {
  return agent.defaultProfile && agent.profiles[agent.defaultProfile] ? agent.defaultProfile : null;
}

/** IDs dos perfis, com o predefinido em primeiro. */
export function orderedProfileIds(agent: AgentDef): string[] {
  const first = agentDefaultProfile(agent);
  const ids = Object.keys(agent.profiles);
  return first ? [first, ...ids.filter((id) => id !== first)] : ids;
}

/** Pasta de configuração de um perfil, ou null se usa a do agente por omissão. */
export function profileConfigDir(profile: Profile): string | null {
  if (!profile.configDir) return null;
  return path.isAbsolute(profile.configDir) ? profile.configDir : path.join(paths.root(), profile.configDir);
}

export async function listProjects(): Promise<ProjectDef[]> {
  let dirs: string[] = [];
  try {
    dirs = (await readdir(paths.projects(), { withFileTypes: true })).filter((d) => d.isDirectory()).map((d) => d.name);
  } catch {
    return [];
  }
  const out: ProjectDef[] = [];
  for (const id of dirs.sort((a, b) => a.localeCompare(b, 'pt'))) {
    if (!(await exists(path.join(paths.projects(), id, 'project.json')))) continue;
    out.push(await loadProject(id));
  }
  return out;
}

export async function loadProject(id: string): Promise<ProjectDef> {
  if (!isSafeName(id)) throw new HttpError(400, tr('Invalid project ID', 'ID de projecto inválido'));
  const file = path.join(paths.projects(), id, 'project.json');
  if (!(await exists(file))) throw new HttpError(404, tr(`Project not found: ${id}`, `Projecto não encontrado: ${id}`));
  const p = await readJson<Partial<ProjectDef>>(file);
  if (!p.repoPath) throw new HttpError(500, tr(`${file} has no repoPath`, `${file} não tem repoPath`));
  return {
    id,
    name: p.name ?? id,
    repoPath: p.repoPath,
    defaultCategories: p.defaultCategories ?? [],
    defaultAgent: p.defaultAgent ?? null,
    defaultProfile: p.defaultProfile ?? null,
    ...(p.archived === true ? { archived: true } : {}),
    ...(isDocsDir(p.docsDir) ? { docsDir: p.docsDir } : {}),
  };
}

export async function updateProject(id: string, patch: Partial<Pick<ProjectDef, 'defaultCategories' | 'defaultAgent' | 'defaultProfile' | 'archived'>>): Promise<ProjectDef> {
  const current = await loadProject(id);
  const next = { ...current, ...patch };
  if (!next.archived) delete next.archived;
  const { id: _omit, ...data } = next;
  await writeJson(path.join(paths.projects(), id, 'project.json'), data);
  return next;
}

/** Uma cópia isolada (`git worktree`) tem um ficheiro `.git` em vez de uma pasta. */
async function isGitWorktree(dir: string): Promise<boolean> {
  try {
    return (await stat(path.join(dir, '.git'))).isFile();
  } catch {
    return false;
  }
}

/** Pastas de devRoot que ainda não estão registadas como projecto, sem as cópias isoladas de outros repos. */
export async function listCandidates(settings: Settings): Promise<string[]> {
  const registered = new Set((await listProjects()).map((p) => path.resolve(p.repoPath).toLowerCase()));
  let entries: string[] = [];
  try {
    entries = (await readdir(settings.devRoot, { withFileTypes: true }))
      .filter((d) => d.isDirectory() && !d.name.startsWith('.') && !d.name.startsWith('_'))
      .map((d) => d.name);
  } catch {
    return [];
  }
  const unregistered = entries.filter((name) => !registered.has(path.resolve(settings.devRoot, name).toLowerCase()));
  const worktree = await Promise.all(unregistered.map((name) => isGitWorktree(path.join(settings.devRoot, name))));
  return unregistered.filter((_, i) => !worktree[i]).sort((a, b) => a.localeCompare(b, 'pt'));
}

export async function createProject(settings: Settings, folder: string): Promise<ProjectDef> {
  if (!isSafeName(folder)) throw new HttpError(400, tr('Invalid folder name', 'Nome de pasta inválido'));
  const repoPath = path.join(settings.devRoot, folder);
  if (!(await exists(repoPath))) throw new HttpError(404, tr(`${repoPath} does not exist`, `Não existe ${repoPath}`));
  const dir = path.join(paths.projects(), folder);
  if (await exists(path.join(dir, 'project.json'))) throw new HttpError(409, tr('The project is already registered', 'O projecto já está registado'));
  const { agents } = await loadAgents();
  const defaultAgent = agents.claude ? 'claude' : (Object.keys(agents)[0] ?? null);
  const defaultProfile = defaultAgent ? (orderedProfileIds(agents[defaultAgent])[0] ?? null) : null;
  await writeJson(path.join(dir, 'project.json'), { name: folder, repoPath, defaultCategories: [], defaultAgent, defaultProfile });
  return loadProject(folder);
}

/** Categorias de instruções disponíveis: global/stacks/*.md e global/topics/*.md (o core vai sempre). */
export async function listCategories(): Promise<string[]> {
  const out: string[] = [];
  for (const group of ['stacks', 'topics']) {
    try {
      for (const f of await readdir(path.join(paths.global(), group))) {
        if (f.toLowerCase().endsWith('.md')) out.push(`${group}/${f.slice(0, -3)}`);
      }
    } catch {
      /* pasta ainda não existe */
    }
  }
  return out.sort();
}
