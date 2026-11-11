import { createServer, type IncomingMessage, type Server, type ServerResponse } from 'node:http';
import { readFile } from 'node:fs/promises';
import path from 'node:path';
import { WebSocketServer } from 'ws';
import {
  HttpError,
  agentDefaultProfile,
  createProject,
  listCandidates,
  listCategories,
  listProjects,
  loadAgents,
  loadProject,
  loadSettings,
  orderedProfileIds,
  profileConfigDir,
  resolveDocsDir,
  saveAgents,
  saveLanguage,
  updateProject,
  type Mode,
} from './config.ts';
import { resolveExecutable } from './command.ts';
import { LANGUAGES, isLanguage, tr } from './i18n.ts';
import { APP_DIR } from './paths.ts';
import {
  attach,
  getAssignment,
  getSession,
  getWorktreeInfo,
  isValidSessionId,
  launch,
  listSessions,
  loadSessions,
  login,
  mergeSession,
  prepareLaunch,
  readInstructions,
  removeSessionWorktree,
  resume,
  runningFor,
  sessionInFolder,
  stop,
  stopPolling,
  type LaunchInput,
} from './sessions.ts';
import { listTasks, readRepoDoc, readTask } from './tasks.ts';
import { repoStatus } from './git.ts';
import { profileModels } from './models.ts';
import { forgetAccount, listAccounts } from './accounts.ts';

// ---------------------------------------------------------------- segurança

/**
 * O servidor lança processos com as permissões do utilizador, por isso:
 * - só aceita o Host 127.0.0.1/localhost na porta certa (evita DNS rebinding);
 * - pedidos que alteram coisas e o WebSocket têm de vir da própria página (Origin).
 */
function allowedOrigins(port: number): Set<string> {
  return new Set([`http://127.0.0.1:${port}`, `http://localhost:${port}`]);
}

function checkHost(req: IncomingMessage, port: number): boolean {
  const host = (req.headers.host ?? '').toLowerCase();
  return host === `127.0.0.1:${port}` || host === `localhost:${port}`;
}

function checkOrigin(req: IncomingMessage, port: number): boolean {
  const origin = req.headers.origin;
  return typeof origin === 'string' && allowedOrigins(port).has(origin.toLowerCase());
}

// ---------------------------------------------------------------- utilitários HTTP

const CONTENT_TYPES: Record<string, string> = {
  '.html': 'text/html; charset=utf-8',
  '.js': 'text/javascript; charset=utf-8',
  '.css': 'text/css; charset=utf-8',
  '.svg': 'image/svg+xml',
  '.json': 'application/json; charset=utf-8',
  '.woff2': 'font/woff2',
};

const VENDOR: Record<string, string> = {
  'xterm.js': 'node_modules/@xterm/xterm/lib/xterm.js',
  'xterm.css': 'node_modules/@xterm/xterm/css/xterm.css',
  'addon-fit.js': 'node_modules/@xterm/addon-fit/lib/addon-fit.js',
  'marked.js': 'node_modules/marked/lib/marked.umd.js',
  'purify.js': 'node_modules/dompurify/dist/purify.min.js',
  'inter-latin.woff2': 'node_modules/@fontsource-variable/inter/files/inter-latin-wght-normal.woff2',
  'inter-latin-ext.woff2': 'node_modules/@fontsource-variable/inter/files/inter-latin-ext-wght-normal.woff2',
  'jetbrains-mono-latin.woff2': 'node_modules/@fontsource-variable/jetbrains-mono/files/jetbrains-mono-latin-wght-normal.woff2',
  'jetbrains-mono-latin-ext.woff2': 'node_modules/@fontsource-variable/jetbrains-mono/files/jetbrains-mono-latin-ext-wght-normal.woff2',
};

function securityHeaders(port: number): Record<string, string> {
  return {
    'X-Content-Type-Options': 'nosniff',
    'X-Frame-Options': 'DENY',
    'Referrer-Policy': 'no-referrer',
    'Content-Security-Policy': [
      "default-src 'self'",
      "script-src 'self'",
      // o xterm.js põe estilos inline nos elementos
      "style-src 'self' 'unsafe-inline'",
      "img-src 'self' data:",
      `connect-src 'self' ws://127.0.0.1:${port} ws://localhost:${port}`,
      "frame-ancestors 'none'",
      "base-uri 'none'",
      "form-action 'none'",
    ].join('; '),
  };
}

function sendJson(res: ServerResponse, status: number, data: unknown): void {
  res.writeHead(status, { 'Content-Type': 'application/json; charset=utf-8', 'Cache-Control': 'no-store' });
  res.end(JSON.stringify(data));
}

async function readBody(req: IncomingMessage): Promise<Record<string, unknown>> {
  const chunks: Buffer[] = [];
  let size = 0;
  for await (const chunk of req) {
    size += (chunk as Buffer).length;
    if (size > 1_000_000) throw new HttpError(413, tr('Request too large', 'Pedido demasiado grande'));
    chunks.push(chunk as Buffer);
  }
  if (!size) return {};
  try {
    const v = JSON.parse(Buffer.concat(chunks).toString('utf8'));
    if (typeof v !== 'object' || v === null || Array.isArray(v)) throw new Error();
    return v as Record<string, unknown>;
  } catch {
    throw new HttpError(400, tr('Invalid JSON', 'JSON inválido'));
  }
}

const asMode = (v: unknown): Mode | undefined => (v === 'browser' || v === 'external' ? v : undefined);
const asString = (v: unknown): string | undefined => (typeof v === 'string' ? v : undefined);

function asLaunchInput(b: Record<string, unknown>): LaunchInput {
  const kinds = ['free', 'integrate', 'detail', 'organize'] as const;
  const kind: LaunchInput['kind'] = kinds.find((k) => k === b.kind) ?? 'task';
  const projectId = asString(b.projectId);
  const agent = asString(b.agent);
  const profile = asString(b.profile);
  if (!projectId || !agent || !profile) throw new HttpError(400, tr('The project, the agent or the profile is missing', 'Faltam o projecto, o agente ou o perfil'));
  const categories = Array.isArray(b.categories) ? b.categories.filter((c): c is string => typeof c === 'string') : undefined;
  return {
    kind,
    projectId,
    taskFile: kind === 'task' || kind === 'detail' ? asString(b.taskFile) : undefined,
    agent,
    profile,
    model: asString(b.model),
    effort: asString(b.effort),
    categories,
    mode: asMode(b.mode),
    isolation: b.isolation === 'worktree' ? 'worktree' : b.isolation === 'repo' ? 'repo' : undefined,
    integrateOf: kind === 'integrate' ? asString(b.integrateOf) : undefined,
  };
}

// ---------------------------------------------------------------- API

type Handler = (params: string[], body: Record<string, unknown>) => Promise<unknown>;
const routes: Array<[string, RegExp, Handler]> = [];
const route = (method: string, pattern: string, handler: Handler) =>
  routes.push([method, new RegExp('^' + pattern.replace(/:\w+/g, '([^/]+)') + '$'), handler]);

route('GET', '/api/state', async () => {
  const settings = await loadSettings();
  const { agents } = await loadAgents();
  return {
    settings: { defaultMode: settings.defaultMode, devRoot: settings.devRoot, tasksPerPage: settings.tasksPerPage, language: settings.language },
    categories: await listCategories(),
    agents: Object.entries(agents).map(([id, a]) => {
      const resolved = resolveExecutable(a.command);
      return {
        id,
        label: a.label,
        installed: !!resolved,
        path: resolved?.path ?? null,
        models: a.models,
        efforts: a.efforts,
        notes: a.notes ?? '',
        canSeparateAccounts: !!a.configDirEnv,
        defaultProfile: agentDefaultProfile(a),
        profiles: orderedProfileIds(a).map((pid) => ({ id: pid, label: a.profiles[pid].label, configDir: profileConfigDir(a.profiles[pid]) })),
      };
    }),
  };
});

route('PUT', '/api/settings/language', async (_p, b) => {
  if (!isLanguage(b.language)) throw new HttpError(400, tr(`Unsupported language. Use one of: ${LANGUAGES.join(', ')}`, `Língua não suportada. Use uma destas: ${LANGUAGES.join(', ')}`));
  await saveLanguage(b.language);
  return { language: b.language };
});

route('GET', '/api/projects', async () => {
  const out = [];
  const settings = await loadSettings();
  for (const p of await listProjects()) {
    const tasks = await listTasks(path.join(p.repoPath, await resolveDocsDir(settings, p))).catch(() => []);
    out.push({ ...p, taskCount: tasks.length, running: runningFor(p.id).map((s) => s.id) });
  }
  return out;
});

route('GET', '/api/candidates', async () => listCandidates(await loadSettings()));

route('POST', '/api/projects', async (_p, b) => createProject(await loadSettings(), asString(b.folder) ?? ''));

route('GET', '/api/projects/:id', async ([id]) => {
  const p = await loadProject(id);
  const docsDir = await resolveDocsDir(await loadSettings(), p);
  const docsPath = path.join(p.repoPath, docsDir);
  return {
    ...p,
    docsDir,
    context: await readRepoDoc(docsPath, 'CONTEXT.md'),
    roadmap: await readRepoDoc(docsPath, 'ROADMAP.md'),
    tasks: await listTasks(docsPath),
    git: await repoStatus(p.repoPath),
    running: runningFor(p.id).map((s) => s.id),
    /** Sessão que está a trabalhar na pasta do repo principal (só pode haver uma). */
    mainBusy: sessionInFolder(p.repoPath)?.id ?? null,
  };
});

route('PUT', '/api/projects/:id', async ([id], b) => {
  const patch: Parameters<typeof updateProject>[1] = {};
  if (Array.isArray(b.defaultCategories)) patch.defaultCategories = b.defaultCategories.filter((c): c is string => typeof c === 'string');
  if (typeof b.defaultAgent === 'string') patch.defaultAgent = b.defaultAgent;
  if (typeof b.defaultProfile === 'string') patch.defaultProfile = b.defaultProfile;
  if (typeof b.archived === 'boolean') patch.archived = b.archived;
  return updateProject(id, patch);
});

route('GET', '/api/projects/:id/tasks/:file', async ([id, file]) => {
  const p = await loadProject(id);
  const docsPath = path.join(p.repoPath, await resolveDocsDir(await loadSettings(), p));
  return { ...(await readTask(docsPath, file)), assignment: await getAssignment(id, file) };
});

route('POST', '/api/preview', async (_p, b) => {
  const r = await prepareLaunch(asLaunchInput(b));
  return {
    command: r.command,
    cwd: r.spec.cwd,
    isolation: r.record.isolation,
    worktree: r.record.worktree ?? null,
    env: r.spec.env,
    mode: r.spec.mode,
    systemPrompt: r.systemPrompt,
    systemPromptParts: r.systemPromptParts,
    instructionsInFile: r.instructionsInFile,
    firstMessage: r.firstMessage,
  };
});

route('GET', '/api/sessions', async () => listSessions());
route('POST', '/api/sessions', async (_p, b) => launch(asLaunchInput(b)));
route('GET', '/api/sessions/:id/instructions', async ([id]) => ({ text: await readInstructions(id) }));
route('POST', '/api/sessions/:id/resume', async ([id], b) => resume(id, asMode(b.mode)));
route('POST', '/api/sessions/:id/stop', async ([id]) => stop(id));
route('GET', '/api/sessions/:id/worktree', async ([id]) => getWorktreeInfo(id));
route('POST', '/api/sessions/:id/merge', async ([id]) => mergeSession(id));
route('POST', '/api/sessions/:id/worktree/remove', async ([id], b) => removeSessionWorktree(id, b.force === true));
route('POST', '/api/sessions/:id/integrate', async ([id], b) => {
  const s = getSession(id);
  if (!s.projectId) throw new HttpError(400, tr('Session without a project', 'Sessão sem projecto'));
  return launch({
    kind: 'integrate',
    integrateOf: id,
    projectId: s.projectId,
    agent: asString(b.agent) ?? s.agent,
    profile: asString(b.profile) ?? s.profile,
    model: s.model,
    effort: s.effort,
    categories: s.categories,
    mode: asMode(b.mode) ?? s.mode,
  });
});

route('GET', '/api/accounts', async () => listAccounts(false));
// Modelos e efforts de um perfil, e o que fica quando se escolhe "por omissão" (POST só para levar o projecto no corpo).
route('POST', '/api/models', async (_p, b) => {
  const agent = asString(b.agent);
  const profile = asString(b.profile);
  if (!agent || !profile) throw new HttpError(400, tr('The agent or the profile is missing', 'Faltam o agente ou o perfil'));
  return profileModels(agent, profile, asString(b.projectId));
});
route('POST', '/api/accounts/refresh', async () => listAccounts(true));

route('POST', '/api/agents/:agent/profiles', async ([agentId], b) => {
  const id = asString(b.id)?.trim().toLowerCase();
  const label = asString(b.label)?.trim();
  if (!id || !/^[a-z0-9-]{1,40}$/.test(id)) throw new HttpError(400, tr('The profile ID may contain only lowercase letters, digits and hyphens', 'O ID do perfil só pode ter letras minúsculas, números e hífens'));
  if (!label || label.length > 60) throw new HttpError(400, tr('The profile name is missing', 'Falta o nome do perfil'));
  const data = await loadAgents();
  const agent = data.agents[agentId];
  if (!agent) throw new HttpError(404, tr('Unknown agent', 'Agente desconhecido'));
  if (!agent.configDirEnv) throw new HttpError(400, tr(`${agent.label} has no configured way of separating accounts yet.`, `O ${agent.label} ainda não tem forma configurada de separar contas.`));
  if (agent.profiles[id]) throw new HttpError(409, tr('A profile with this ID already exists', 'Já existe um perfil com esse ID'));
  agent.profiles[id] = { label, configDir: `perfis/${agentId}-${id}` };
  await saveAgents(data);
  return { id, label };
});

// Muda só o nome que se vê; o ID fica (é o que está nas sessões, nas atribuições e no nome da pasta de login).
route('PUT', '/api/agents/:agent/profiles/:profile', async ([agentId, profileId], b) => {
  const label = asString(b.label)?.trim();
  if (!label || label.length > 60) throw new HttpError(400, tr('The profile name is missing', 'Falta o nome do perfil'));
  const data = await loadAgents();
  const profile = data.agents[agentId]?.profiles[profileId];
  if (!profile) throw new HttpError(404, tr('Unknown profile', 'Perfil desconhecido'));
  profile.label = label;
  await saveAgents(data);
  return { id: profileId, label };
});

route('PUT', '/api/agents/:agent/default-profile', async ([agentId], b) => {
  const profileId = asString(b.profile);
  if (!profileId) throw new HttpError(400, tr('The profile is missing', 'Falta o perfil'));
  const data = await loadAgents();
  const agent = data.agents[agentId];
  if (!agent?.profiles[profileId]) throw new HttpError(404, tr('Unknown profile', 'Perfil desconhecido'));
  agent.defaultProfile = profileId;
  await saveAgents(data);
  return { defaultProfile: profileId };
});

route('POST', '/api/agents/:agent/profiles/:profile/login', async ([agentId, profileId], b) => {
  forgetAccount(agentId, profileId);
  return login(agentId, profileId, asMode(b.mode));
});

async function handleApi(req: IncomingMessage, res: ServerResponse, pathname: string, port: number): Promise<void> {
  const method = req.method ?? 'GET';
  if (method !== 'GET' && !checkOrigin(req, port)) throw new HttpError(403, tr('Origin not allowed', 'Origem não autorizada'));
  if (method !== 'GET' && !/^application\/json\b/i.test(req.headers['content-type'] ?? '')) {
    throw new HttpError(415, 'Use application/json');
  }
  for (const [m, re, handler] of routes) {
    if (m !== method) continue;
    const match = re.exec(pathname);
    if (!match) continue;
    const params = match.slice(1).map((s) => decodeURIComponent(s));
    const body = method === 'GET' ? {} : await readBody(req);
    sendJson(res, 200, await handler(params, body));
    return;
  }
  throw new HttpError(404, tr('Unknown route', 'Rota desconhecida'));
}

// ---------------------------------------------------------------- ficheiros estáticos

async function serveStatic(res: ServerResponse, pathname: string): Promise<void> {
  let file: string | undefined;
  if (pathname === '/' || pathname === '/index.html') file = path.join(APP_DIR, 'public', 'index.html');
  else if (pathname.startsWith('/vendor/')) {
    const rel = VENDOR[pathname.slice('/vendor/'.length)];
    if (rel) file = path.join(APP_DIR, rel);
  } else if (/^\/[\w-]+\.(js|css|svg)$/.test(pathname)) file = path.join(APP_DIR, 'public', pathname.slice(1));
  if (!file) throw new HttpError(404, tr('Not found', 'Não encontrado'));
  let data: Buffer;
  try {
    data = await readFile(file);
  } catch {
    throw new HttpError(404, tr('Not found', 'Não encontrado'));
  }
  res.writeHead(200, { 'Content-Type': CONTENT_TYPES[path.extname(file)] ?? 'application/octet-stream', 'Cache-Control': 'no-cache' });
  res.end(data);
}

// ---------------------------------------------------------------- arranque

export interface Running {
  server: Server;
  port: number;
  close: () => Promise<void>;
}

export async function startServer(opts: { port?: number } = {}): Promise<Running> {
  const settings = await loadSettings();
  await loadSessions();
  let port = opts.port ?? settings.port;

  const server = createServer((req, res) => {
    for (const [k, v] of Object.entries(securityHeaders(port))) res.setHeader(k, v);
    if (!checkHost(req, port)) {
      sendJson(res, 403, { error: tr('Host not allowed', 'Host não autorizado') });
      return;
    }
    const pathname = new URL(req.url ?? '/', 'http://x').pathname;
    const work = pathname.startsWith('/api/') ? handleApi(req, res, pathname, port) : serveStatic(res, pathname);
    work.catch((e: unknown) => {
      const status = e instanceof HttpError ? e.status : 500;
      if (status === 500) console.error(e);
      if (!res.headersSent) sendJson(res, status, { error: (e as Error).message });
      else res.end();
    });
  });

  const wss = new WebSocketServer({ noServer: true, maxPayload: 1_000_000 });
  server.on('upgrade', (req, socket, head) => {
    const m = /^\/ws\/sessions\/([^/?]+)/.exec(req.url ?? '');
    const id = m ? decodeURIComponent(m[1]) : '';
    if (!checkHost(req, port) || !checkOrigin(req, port) || !isValidSessionId(id)) {
      socket.write('HTTP/1.1 403 Forbidden\r\n\r\n');
      socket.destroy();
      return;
    }
    wss.handleUpgrade(req, socket, head, (ws) => {
      void attach(id, ws).catch(() => ws.close(1011));
    });
  });

  await new Promise<void>((resolve, reject) => {
    server.once('error', reject);
    server.listen(port, '127.0.0.1', () => resolve());
  });
  const addr = server.address();
  if (addr && typeof addr === 'object') port = addr.port;

  return {
    server,
    port,
    close: () =>
      new Promise<void>((resolve) => {
        stopPolling();
        for (const ws of wss.clients) ws.terminate();
        server.close(() => resolve());
      }),
  };
}
