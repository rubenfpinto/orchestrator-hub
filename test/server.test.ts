/**
 * Teste de integração: servidor real numa pasta temporária, com um agente falso (node -e)
 * lançado num pseudo-terminal a sério. Não usa nenhum CLI de IA.
 * Com ORCH_TEST_EXTERNAL=1 testa também a janela externa (abre e fecha uma consola).
 */
import { after, before, test } from 'node:test';
import assert from 'node:assert/strict';
import { execFileSync, spawnSync } from 'node:child_process';
import { existsSync, mkdtempSync, mkdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { request } from 'node:http';
import { tmpdir } from 'node:os';
import path from 'node:path';
import WebSocket from 'ws';
import { setRoot } from '../src/paths.ts';
import { startServer, type Running } from '../src/server.ts';

const root = mkdtempSync(path.join(tmpdir(), 'orch-test-'));
const repo = path.join(root, 'dev', 'Demo');
let srv: Running;
let base: string;
let origin: string;

// Agente falso: mostra os argumentos e o ambiente, repete o que recebe, sai com 3 ao receber "q".
const FAKE = [
  "console.log('FAKE-AGENT', JSON.stringify(process.argv.slice(1)), 'CFG=' + (process.env.FAKE_CFG || '-'), 'CC=' + (process.env.CLAUDECODE || '-'));",
  "process.stdin.on('data', (d) => { const s = String(d); process.stdout.write('ECHO:' + s.trim() + '\\n'); if (s.includes('q')) process.exit(3); });",
].join(' ');

function setup(): void {
  mkdirSync(path.join(repo, 'tasks'), { recursive: true });
  writeFileSync(path.join(repo, 'CONTEXT.md'), '# Demo\n');
  writeFileSync(path.join(repo, 'tasks', '001-pronta.md'), '---\nid: 001\ntitle: Task pronta\nstatus: pronta\n---\n\n## Objectivo\nx\n');
  writeFileSync(path.join(repo, 'tasks', 'README.md'), '# Tasks\n\nExplicação da pasta.\n');
  writeFileSync(path.join(repo, 'tasks', '002-ideia.md'), '---\nid: 002\ntitle: Ideia\nstatus: por-detalhar\n---\n');
  writeFileSync(path.join(root, 'settings.json'), JSON.stringify({ port: 0, devRoot: path.join(root, 'dev'), defaultMode: 'browser', envRemove: ['CLAUDECODE'] }));
  writeFileSync(
    path.join(root, 'agents.json'),
    JSON.stringify({
      agents: {
        fake: {
          label: 'Falso',
          command: process.execPath,
          configDirEnv: 'FAKE_CFG',
          models: ['m1'],
          efforts: ['low'],
          systemPrompt: 'flag',
          sessionId: 'preset',
          activityHooks: true,
          usage: 'claude-transcript',
          args: {
            launch: [['-e', FAKE, '--'], ['--add-dir', '{extraDir}'], ['--model', '{model}'], ['--settings', '{settings}'], ['--sp', '{systemPrompt}'], ['{firstMessage}']],
            resume: [['-e', FAKE, '--'], ['resumed', '{sessionId}']],
            login: [['-e', "console.log('LOGIN')"]],
          },
          profiles: { a: { label: 'A', configDir: 'perfis/fake-a' } },
        },
        // Mostra o diálogo de confiança como o terminal o mostra, com movimentos do cursor no lugar dos espaços.
        trust: {
          label: 'Confiança',
          command: process.execPath,
          configDirEnv: null,
          models: [],
          efforts: [],
          systemPrompt: 'flag',
          sessionId: 'preset',
          activityHooks: true,
          args: {
            launch: [['-e', "process.stdout.write('Yes,\\x1b[1CI trust\\x1b[1Cthis folder\\n'); process.stdin.on('data', () => {});"]],
            resume: [],
            login: [],
          },
          profiles: { p: { label: 'P', configDir: null } },
        },
        // Sem comando de conta em JSON: lista os modelos em texto e escreve o email num log.
        sonda: {
          label: 'Sonda',
          command: process.execPath,
          configDirEnv: null,
          models: [],
          efforts: ['low'],
          systemPrompt: 'firstMessage',
          sessionId: 'none',
          probe: {
            args: ['-e', "console.log('A procurar...\\nm-um\\tModelo Um\\nm-dois\\tModelo Dois')"],
            notLoggedIn: 'Please sign in',
            emailLog: path.join(root, 'sonda.log'),
            emailPattern: 'authenticated successfully as (\\S+)',
          },
          args: { launch: [], resume: [], login: [] },
          profiles: { p: { label: 'P', configDir: null } },
        },
        'sonda-sem-login': {
          label: 'Sonda sem login',
          command: process.execPath,
          configDirEnv: null,
          models: ['da-lista'],
          efforts: [],
          systemPrompt: 'firstMessage',
          sessionId: 'none',
          probe: { args: ['-e', "console.error('Error: Please sign in to view available models.')"], notLoggedIn: 'Please sign in' },
          args: { launch: [], resume: [], login: [] },
          profiles: { p: { label: 'P', configDir: null } },
        },
      },
    }),
  );
  mkdirSync(path.join(root, 'global', 'stacks'), { recursive: true });
  writeFileSync(path.join(root, 'global', 'core.md'), 'REGRA-CORE');
  writeFileSync(path.join(root, 'global', 'stacks', 'dotnet.md'), 'REGRA-DOTNET');
  mkdirSync(path.join(root, 'global', 'modes'), { recursive: true });
  writeFileSync(path.join(root, 'global', 'modes', 'detail.md'), 'MODO-DETALHAR');
  writeFileSync(path.join(root, 'global', 'modes', 'organize.md'), 'MODO-ORGANIZAR regras em {projectRules}; {desconhecido}');
  writeFileSync(path.join(root, 'global', 'modes', 'task-template.md'), 'TEMPLATE-TASK');
  mkdirSync(path.join(root, 'projects', 'Demo'), { recursive: true });
  writeFileSync(path.join(root, 'projects', 'Demo', 'project.json'), JSON.stringify({ name: 'Demo', repoPath: repo, defaultCategories: ['stacks/dotnet'] }));
  writeFileSync(path.join(root, 'projects', 'Demo', 'rules.md'), 'REGRA-PROJECTO');
  mkdirSync(path.join(root, 'dev', 'OutraPasta'), { recursive: true });
  mkdirSync(path.join(root, 'dev', 'Demo-copia'), { recursive: true });
  writeFileSync(path.join(root, 'dev', 'Demo-copia', '.git'), 'gitdir: ../Demo/.git/worktrees/Demo-copia\n');
  const g = (...args: string[]) => execFileSync('git', ['-C', repo, ...args], { stdio: 'pipe' });
  g('init', '-q', '-b', 'main');
  g('config', 'user.name', 'Teste');
  g('config', 'user.email', 'teste@example.com');
  g('config', 'core.autocrlf', 'false');
  g('add', '.');
  g('commit', '-q', '-m', 'inicial');
}

const git = (cwd: string, ...args: string[]) => execFileSync('git', ['-C', cwd, ...args], { encoding: 'utf8' }).trim();
const sleep = (ms: number) => new Promise((r) => setTimeout(r, ms));
const sessions = async () => (await call('GET', '/api/sessions')).data as any[];

async function call(method: string, url: string, body?: unknown, headers: Record<string, string> = { Origin: origin }) {
  const res = await fetch(base + url, {
    method,
    headers: { ...(body !== undefined ? { 'Content-Type': 'application/json' } : {}), ...headers },
    body: body !== undefined ? JSON.stringify(body) : undefined,
  });
  return { status: res.status, data: (await res.json()) as any };
}

/** Texto do terminal sem sequências de escape nem quebras de linha (o ConPTY pode partir linhas longas). */
const flat = (s: string) => s.replace(/\x1b\][^\x07]*\x07/g, '').replace(/\x1b\[[0-9;?]*[A-Za-z]/g, '').replace(/[\r\n]/g, '');

/** Liga ao terminal e junta a saída até aparecer o padrão (ou a sessão terminar). */
function openTerm(id: string) {
  const ws = new WebSocket(`ws://127.0.0.1:${srv.port}/ws/sessions/${id}`, { origin });
  let out = '';
  let exit: any = null;
  const waiters: Array<() => void> = [];
  ws.on('message', (raw) => {
    const m = JSON.parse(String(raw));
    if (m.t === 'd') out += m.d;
    if (m.t === 'exit') exit = m;
    waiters.splice(0).forEach((w) => w());
  });
  const until = (cond: () => boolean, ms = 15000) =>
    new Promise<void>((resolve, reject) => {
      const t = setTimeout(() => reject(new Error(`timeout; saída até agora:\n${out}`)), ms);
      const check = () => (cond() ? (clearTimeout(t), resolve()) : waiters.push(check));
      check();
    });
  const opened = new Promise<void>((r, j) => (ws.once('open', () => r()), ws.once('error', j)));
  return { ws, opened, until, out: () => out, exit: () => exit };
}

before(async () => {
  setup();
  process.env.CLAUDECODE = '1'; // tem de ser retirada do ambiente do agente
  setRoot(root);
  srv = await startServer({ port: 0 });
  base = `http://127.0.0.1:${srv.port}`;
  origin = base;
});

after(async () => {
  await srv.close();
  // O node-pty deixa um processo de apoio que mantém o Node vivo.
  setTimeout(() => process.exit(process.exitCode ?? 0), 200).unref();
});

test('estado, projectos e tasks', async () => {
  const st = await call('GET', '/api/state');
  assert.equal(st.status, 200);
  assert.deepEqual(st.data.categories, ['stacks/dotnet']);
  assert.equal(st.data.agents[0].installed, true);

  const list = await call('GET', '/api/projects');
  assert.equal(list.data.length, 1);
  assert.equal(list.data[0].taskCount, 2);

  const p = await call('GET', '/api/projects/Demo');
  assert.equal(p.data.context, '# Demo\n');
  assert.deepEqual(p.data.tasks.map((t: any) => t.status), ['pronta', 'por-detalhar'], 'o tasks/README.md não conta como task');
  assert.equal((await call('GET', '/api/projects/Demo/tasks/README.md')).status, 400);

  const cand = await call('GET', '/api/candidates');
  assert.deepEqual(cand.data, ['OutraPasta'], 'as cópias isoladas (git worktree) não aparecem');
});

test('documentos em docs/: CONTEXT.md, ROADMAP.md e tasks lidos de lá, e o agente sabe onde estão', async () => {
  const docsRepo = path.join(root, 'outros', 'ComDocs');
  mkdirSync(path.join(docsRepo, 'docs', 'tasks'), { recursive: true });
  writeFileSync(path.join(docsRepo, 'docs', 'CONTEXT.md'), '# Com docs\n');
  writeFileSync(path.join(docsRepo, 'docs', 'ROADMAP.md'), '# Roadmap\n');
  writeFileSync(path.join(docsRepo, 'docs', 'tasks', '001-a.md'), '---\nid: 001\ntitle: Em docs\nstatus: pronta\n---\n');
  const projDir = path.join(root, 'projects', 'ComDocs');
  mkdirSync(projDir, { recursive: true });
  writeFileSync(path.join(projDir, 'project.json'), JSON.stringify({ name: 'ComDocs', repoPath: docsRepo }));
  try {
    const p = (await call('GET', '/api/projects/ComDocs')).data;
    assert.equal(p.docsDir, 'docs');
    assert.equal(p.context, '# Com docs\n');
    assert.equal(p.roadmap, '# Roadmap\n');
    assert.deepEqual(p.tasks.map((t: any) => t.title), ['Em docs']);
    assert.equal((await call('GET', '/api/projects')).data.find((x: any) => x.id === 'ComDocs').taskCount, 1);
    assert.equal(JSON.parse(readFileSync(path.join(projDir, 'project.json'), 'utf8')).docsDir, undefined, 'a detecção não fica guardada');

    const r = await call('POST', '/api/preview', { kind: 'task', projectId: 'ComDocs', taskFile: '001-a.md', agent: 'fake', profile: 'a' });
    assert.equal(r.status, 200, JSON.stringify(r.data));
    assert.match(r.data.firstMessage, /Read docs\/CONTEXT\.md first and then docs\/tasks\/001-a\.md/);
    assert.match(r.data.systemPrompt, /are kept in `docs\/`/);

    // O Demo tem os documentos na raiz: as tasks continuam a ler-se de lá, mas o Organizar propõe passá-los para docs/.
    const demo = await call('POST', '/api/preview', { kind: 'task', projectId: 'Demo', taskFile: '001-pronta.md', agent: 'fake', profile: 'a' });
    assert.match(demo.data.systemPrompt, /are kept at the repository root/);
    assert.doesNotMatch(demo.data.systemPrompt, /git mv/);
    const org = await call('POST', '/api/preview', { kind: 'organize', projectId: 'Demo', agent: 'fake', profile: 'a' });
    assert.match(org.data.systemPrompt, /are kept in `docs\/`[\s\S]*currently at the repository root[\s\S]*moving them to `docs\/` with `git mv`/);

    // Definido à mão no project.json, vale mais do que a detecção.
    writeFileSync(path.join(projDir, 'project.json'), JSON.stringify({ name: 'ComDocs', repoPath: docsRepo, docsDir: '' }));
    const manual = (await call('GET', '/api/projects/ComDocs')).data;
    assert.equal(manual.docsDir, '');
    assert.equal(manual.context, null);
  } finally {
    rmSync(projDir, { recursive: true, force: true });
  }
});

test('agente sem comando de conta: conta e modelos a partir do comando de texto e do log', async () => {
  writeFileSync(path.join(root, 'sonda.log'), 'I1105 OAuth: authenticated successfully as antigo@example.com\nI1105 OAuth: authenticated successfully as conta@example.com\n');
  const accounts = (await call('GET', '/api/accounts')).data;
  assert.equal(accounts['sonda/p'].loggedIn, true);
  assert.equal(accounts['sonda/p'].email, 'conta@example.com', 'fica a última conta do log');
  assert.equal(accounts['sonda-sem-login/p'].loggedIn, false);
  assert.equal(accounts['sonda-sem-login/p'].email, null);

  const models = (await call('POST', '/api/models', { agent: 'sonda', profile: 'p' })).data;
  assert.equal(models.source, 'agent');
  assert.deepEqual(models.models.map((m: any) => [m.value, m.label]), [['m-um', 'Modelo Um'], ['m-dois', 'Modelo Dois']]);
  assert.deepEqual(models.models[0].efforts, ['low']);

  const fallback = (await call('POST', '/api/models', { agent: 'sonda-sem-login', profile: 'p' })).data;
  assert.equal(fallback.source, 'agents.json', 'sem login fica a lista do agents.json');
  assert.deepEqual(fallback.models.map((m: any) => m.value), ['da-lista']);
});

test('tipos de letra servidos localmente', async () => {
  for (const name of ['inter-latin', 'inter-latin-ext', 'jetbrains-mono-latin', 'jetbrains-mono-latin-ext']) {
    const res = await fetch(`${base}/vendor/${name}.woff2`);
    assert.equal(res.status, 200, name);
    assert.equal(res.headers.get('content-type'), 'font/woff2', name);
    await res.arrayBuffer();
  }
});

test('segurança: Host, Origin e Content-Type', async () => {
  const noOrigin = await call('POST', '/api/projects', { folder: 'OutraPasta' }, {});
  assert.equal(noOrigin.status, 403);
  const evil = await call('POST', '/api/projects', { folder: 'OutraPasta' }, { Origin: 'http://evil.example' });
  assert.equal(evil.status, 403);

  const badHost = await new Promise<number>((resolve) => {
    const req = request({ host: '127.0.0.1', port: srv.port, path: '/api/state', headers: { Host: 'evil.example' } }, (res) => {
      res.resume();
      resolve(res.statusCode ?? 0);
    });
    req.end();
  });
  assert.equal(badHost, 403);

  const ws = new WebSocket(`ws://127.0.0.1:${srv.port}/ws/sessions/20260101-000000-abcd`, { origin: 'http://evil.example' });
  const err = await new Promise<string>((resolve) => ws.on('error', (e) => resolve(e.message)));
  assert.match(err, /403/);
});

test('pré-visualização: instruções, primeira mensagem e perfil', async () => {
  const r = await call('POST', '/api/preview', { kind: 'task', projectId: 'Demo', taskFile: '001-pronta.md', agent: 'fake', profile: 'a', model: 'm1' });
  assert.equal(r.status, 200, JSON.stringify(r.data));
  assert.deepEqual(r.data.systemPromptParts, ['global/core.md', 'global/stacks/dotnet.md', 'projects/Demo/rules.md', 'global/modes/task-template.md']);
  assert.match(r.data.systemPrompt, /REGRA-CORE[\s\S]*REGRA-DOTNET[\s\S]*REGRA-PROJECTO/);
  assert.match(r.data.firstMessage, /tasks\/001-pronta\.md/);
  assert.equal(r.data.env.FAKE_CFG, path.join(root, 'perfis', 'fake-a'));
  assert.equal(r.data.instructionsInFile, false);
});

test('task por detalhar não se lança', async () => {
  const r = await call('POST', '/api/sessions', { kind: 'task', projectId: 'Demo', taskFile: '002-ideia.md', agent: 'fake', profile: 'a' });
  assert.equal(r.status, 400);
  assert.match(r.data.error, /por-detalhar/);
});

test('língua: inglês por omissão, muda no settings.json e as mensagens do servidor acompanham', async () => {
  assert.equal((await call('GET', '/api/state')).data.settings.language, 'en');
  const missing = () => call('GET', '/api/projects/NaoExiste');
  assert.match((await missing()).data.error, /^Project not found/);

  assert.equal((await call('PUT', '/api/settings/language', { language: 'xx' })).status, 400);
  const pt = await call('PUT', '/api/settings/language', { language: 'pt' });
  assert.equal(pt.status, 200, JSON.stringify(pt.data));
  try {
    const saved = JSON.parse(readFileSync(path.join(root, 'settings.json'), 'utf8'));
    assert.equal(saved.language, 'pt');
    assert.equal(saved.devRoot, path.join(root, 'dev'), 'os outros campos ficam');
    assert.equal((await call('GET', '/api/state')).data.settings.language, 'pt');
    assert.match((await missing()).data.error, /^Projecto não encontrado/);
  } finally {
    await call('PUT', '/api/settings/language', { language: 'en' });
  }
  assert.match((await missing()).data.error, /^Project not found/);
});

test('detalhar: aceita task por-detalhar e junta as instruções do modo', async () => {
  const r = await call('POST', '/api/preview', { kind: 'detail', projectId: 'Demo', taskFile: '002-ideia.md', agent: 'fake', profile: 'a' });
  assert.equal(r.status, 200, JSON.stringify(r.data));
  assert.deepEqual(r.data.systemPromptParts.slice(-2), ['global/modes/detail.md', 'global/modes/task-template.md']);
  assert.match(r.data.firstMessage, /detail the task tasks\/002-ideia\.md/);
  assert.doesNotMatch(r.data.command, /--add-dir/);
});

test('organizar: sempre no repo principal, com acesso à pasta do projecto no Orchestrator', async () => {
  const r = await call('POST', '/api/preview', { kind: 'organize', projectId: 'Demo', agent: 'fake', profile: 'a', isolation: 'worktree' });
  assert.equal(r.status, 200, JSON.stringify(r.data));
  assert.equal(r.data.isolation, 'repo');
  assert.equal(r.data.cwd, repo);
  const projDir = path.join(root, 'projects', 'Demo');
  assert.ok(r.data.systemPrompt.includes(`MODO-ORGANIZAR regras em ${path.join(projDir, 'rules.md')}; {desconhecido}`), r.data.systemPrompt);
  assert.match(r.data.systemPrompt, /TEMPLATE-TASK/);
  assert.ok(r.data.command.includes('--add-dir'), r.data.command);
  assert.ok(r.data.command.includes(projDir), r.data.command);
  assert.match(r.data.firstMessage, /Organise mode/);
});

test('modelos do perfil: lista do catálogo da conta e o que fica por omissão', async () => {
  const cfg = path.join(root, 'perfis', 'fake-a');
  mkdirSync(path.join(cfg, 'cache', 'model-catalog'), { recursive: true });
  writeFileSync(
    path.join(cfg, 'cache', 'model-catalog', 'org-x-cc.json'),
    JSON.stringify({
      catalog: {
        config: {
          models: [
            { id: 'm-grande-2', name: 'Grande 2', section: 'main', runtime: { effort_levels: ['low', 'high'], default_effort: 'low' } },
            { id: 'm-caro-1', name: 'Caro 1', section: 'main', badge: { message: 'Requires usage credits' }, runtime: { effort_levels: ['high'], default_effort: 'high' } },
            { id: 'm-grande-1', name: 'Grande 1', section: 'overflow', runtime: { effort_levels: ['low'] } },
          ],
          provider_alias_targets: { grande: { default: 'm-grande-2' } },
        },
      },
    }),
  );
  writeFileSync(path.join(cfg, 'settings.json'), JSON.stringify({ model: 'grande', modelSettings: { 'm-grande-2': { effortLevel: 'high' } } }));
  const r = await call('POST', '/api/models', { agent: 'fake', profile: 'a', projectId: 'Demo' });
  assert.equal(r.status, 200, JSON.stringify(r.data));
  assert.equal(r.data.source, 'catalog');
  assert.deepEqual(r.data.models.map((m: any) => [m.value, m.older]), [['grande', false], ['m-caro-1', false], ['m-grande-1', true]]);
  assert.match(r.data.models[1].note, /credits outside the plan/);
  assert.deepEqual(r.data.defaultModel, { value: 'grande', from: 'profile settings.json', label: 'Grande 2 (grande)' });
  assert.equal(r.data.defaultEffort.value, 'high');
  assert.equal(r.data.models[1].defaultEffort.from, 'recommended for the model');

  // as definições do projecto no Orchestrator ganham às do perfil
  writeFileSync(path.join(root, 'projects', 'Demo', 'settings.json'), JSON.stringify({ effortLevel: 'low' }));
  const r2 = await call('POST', '/api/models', { agent: 'fake', profile: 'a', projectId: 'Demo' });
  assert.deepEqual(r2.data.defaultEffort, { value: 'low', from: 'project settings.json in the Orchestrator' });
  rmSync(path.join(root, 'projects', 'Demo', 'settings.json'));
});

test('terminal no browser: lança, recebe input, termina, guarda log e retoma', async () => {
  const r = await call('POST', '/api/sessions', { kind: 'task', projectId: 'Demo', taskFile: '001-pronta.md', agent: 'fake', profile: 'a', model: 'm1', mode: 'browser' });
  assert.equal(r.status, 200, JSON.stringify(r.data));
  const id = r.data.id;

  assert.equal(r.data.isolation, 'repo');

  const t = openTerm(id);
  await t.opened;
  await t.until(() => flat(t.out()).includes('CC='));
  const line = flat(t.out());
  assert.ok(line.includes('FAKE-AGENT'), line);
  assert.ok(line.includes('--model'), line);
  assert.ok(line.includes('REGRA-CORE'), 'system prompt passado como argumento');
  assert.ok(line.includes('tasks/001-pronta.md'), 'primeira mensagem passada como argumento');
  assert.ok(line.includes('CFG=' + path.join(root, 'perfis', 'fake-a')), 'pasta do perfil no ambiente');
  assert.ok(line.includes('CC=-'), 'CLAUDECODE retirada do ambiente');
  // definições com os hooks de estado
  const settingsFile = path.join(root, '.state', 'sessions', id, 'agent-settings.json');
  assert.ok(line.includes('--settings'), 'recebe --settings');
  const hooksCfg = JSON.parse(readFileSync(settingsFile, 'utf8'));
  for (const ev of ['SessionStart', 'UserPromptSubmit', 'PostToolUse', 'Notification', 'Stop']) assert.ok(hooksCfg.hooks[ev]?.length, `hook ${ev}`);
  assert.match(hooksCfg.hooks.Stop[0].hooks[0].command, /hook\.ts/);
  assert.deepEqual(hooksCfg.attribution, { commit: '', pr: '' }, 'commits sem Co-Authored-By');

  t.ws.send(JSON.stringify({ t: 'i', d: 'hello q\r' }));
  await t.until(() => t.exit() !== null);
  assert.ok(flat(t.out()).includes('ECHO:hello q'), flat(t.out()));
  assert.equal(t.exit().code, 3);
  t.ws.close();

  const s = (await call('GET', '/api/sessions')).data.find((x: any) => x.id === id);
  assert.equal(s.status, 'ended');
  assert.equal(s.exitCode, 3);
  assert.ok(s.agentSessionId);
  const log = readFileSync(path.join(root, '.state', 'sessions', id, 'output.log'), 'utf8');
  assert.match(log, /FAKE-AGENT/);
  const assignments = JSON.parse(readFileSync(path.join(root, '.state', 'assignments.json'), 'utf8'));
  assert.equal(assignments['Demo/001-pronta.md'].model, 'm1');

  // ver o log de uma sessão terminada
  const old = openTerm(id);
  await old.until(() => old.exit() !== null);
  assert.match(old.out(), /FAKE-AGENT/);
  old.ws.close();

  // retomar com o mesmo ID do agente
  const rr = await call('POST', `/api/sessions/${id}/resume`, { mode: 'browser' });
  assert.equal(rr.status, 200, JSON.stringify(rr.data));
  assert.equal(rr.data.resumeOf, id);
  const t2 = openTerm(rr.data.id);
  await t2.until(() => flat(t2.out()).includes('CC='));
  assert.ok(flat(t2.out()).includes(s.agentSessionId), 'resume recebe o ID da sessão do agente');

  // terminar pelo Orchestrator
  const st = await call('POST', `/api/sessions/${rr.data.id}/stop`, {});
  assert.equal(st.status, 200);
  await t2.until(() => t2.exit() !== null);
  t2.ws.close();
});

test('login de um perfil corre na pasta do perfil', async () => {
  const r = await call('POST', '/api/agents/fake/profiles/a/login', { mode: 'browser' });
  assert.equal(r.status, 200, JSON.stringify(r.data));
  const t = openTerm(r.data.id);
  await t.until(() => t.exit() !== null);
  assert.match(t.out(), /LOGIN/);
  t.ws.close();
});

test('adicionar perfil e projecto', async () => {
  const p = await call('POST', '/api/agents/fake/profiles', { id: 'pessoal', label: 'Pessoal' });
  assert.equal(p.status, 200);
  const agents = JSON.parse(readFileSync(path.join(root, 'agents.json'), 'utf8'));
  assert.equal(agents.agents.fake.profiles.pessoal.configDir, 'perfis/fake-pessoal');
  // mudar o nome: só o label muda, o ID e a pasta de login ficam
  const ren = await call('PUT', '/api/agents/fake/profiles/pessoal', { label: 'Conta pessoal' });
  assert.equal(ren.status, 200, JSON.stringify(ren.data));
  const after = JSON.parse(readFileSync(path.join(root, 'agents.json'), 'utf8')).agents.fake.profiles.pessoal;
  assert.deepEqual(after, { label: 'Conta pessoal', configDir: 'perfis/fake-pessoal' });
  assert.equal((await call('PUT', '/api/agents/fake/profiles/nao-existe', { label: 'x' })).status, 404);
  assert.equal((await call('PUT', '/api/agents/fake/profiles/pessoal', { label: '  ' })).status, 400);

  // perfil predefinido: fica em primeiro na lista e é o dos projectos novos
  const fakeAgent = async () => (await call('GET', '/api/state')).data.agents.find((a: any) => a.id === 'fake');
  assert.deepEqual((await fakeAgent()).profiles.map((p: any) => p.id), ['a', 'pessoal']);
  assert.equal((await fakeAgent()).defaultProfile, null);
  const def = await call('PUT', '/api/agents/fake/default-profile', { profile: 'pessoal' });
  assert.equal(def.status, 200, JSON.stringify(def.data));
  assert.deepEqual((await fakeAgent()).profiles.map((p: any) => p.id), ['pessoal', 'a']);
  assert.equal((await fakeAgent()).defaultProfile, 'pessoal');
  assert.equal((await call('PUT', '/api/agents/fake/default-profile', { profile: 'nao-existe' })).status, 404);
  assert.equal((await call('PUT', '/api/agents/fake/default-profile', {})).status, 400);

  const proj = await call('POST', '/api/projects', { folder: 'OutraPasta' });
  assert.equal(proj.status, 200);
  assert.equal(proj.data.repoPath, path.join(root, 'dev', 'OutraPasta'));
  assert.equal(proj.data.defaultProfile, 'pessoal');

  // arquivar: fica marcado no project.json e some quando se desarquiva
  const arch = await call('PUT', '/api/projects/OutraPasta', { archived: true });
  assert.equal(arch.status, 200, JSON.stringify(arch.data));
  const listed = (await call('GET', '/api/projects')).data.find((p: any) => p.id === 'OutraPasta');
  assert.equal(listed.archived, true);
  const file = path.join(root, 'projects', 'OutraPasta', 'project.json');
  assert.equal(JSON.parse(readFileSync(file, 'utf8')).archived, true);
  await call('PUT', '/api/projects/OutraPasta', { archived: false });
  assert.equal('archived' in JSON.parse(readFileSync(file, 'utf8')), false);
});

const HOOK = path.resolve(import.meta.dirname, '..', 'src', 'hook.ts');
const fireHook = (sessionId: string, event: object) =>
  spawnSync(process.execPath, [HOOK, path.join(root, '.state', 'sessions', sessionId)], { input: JSON.stringify(event) });

async function waitFor<T>(what: string, fn: () => Promise<T | undefined | false>, ms = 8000): Promise<T> {
  const end = Date.now() + ms;
  while (Date.now() < end) {
    const v = await fn();
    if (v) return v;
    await sleep(200);
  }
  throw new Error(`timeout à espera de: ${what}`);
}

const stateOf = async (id: string) => (await sessions()).find((s) => s.id === id)?.activity;

test('diálogo de confiança: precisa de ti até responder', async () => {
  const r = await call('POST', '/api/sessions', { kind: 'free', projectId: 'Demo', agent: 'trust', profile: 'p' });
  assert.equal(r.status, 200, JSON.stringify(r.data));
  const t = openTerm(r.data.id);
  await t.opened;
  const a = await waitFor('precisa de ti', async () => {
    const s = await stateOf(r.data.id);
    return s?.state === 'needs' ? s : undefined;
  });
  assert.match(a.message, /down arrow/);
  t.ws.send(JSON.stringify({ t: 'i', d: '\r' }));
  await waitFor('a trabalhar', async () => (await stateOf(r.data.id))?.state === 'working');
  await call('POST', `/api/sessions/${r.data.id}/stop`, {});
  await t.until(() => t.exit() !== null);
  t.ws.close();
});

test('diálogo de confiança: o mesmo texto depois do arranque não conta', async () => {
  const r = await call('POST', '/api/sessions', { kind: 'free', projectId: 'Demo', agent: 'fake', profile: 'a' });
  assert.equal(r.status, 200, JSON.stringify(r.data));
  const t = openTerm(r.data.id);
  await t.opened;
  await t.until(() => flat(t.out()).includes('CC='));
  fireHook(r.data.id, { hook_event_name: 'Stop' });
  await waitFor('à espera', async () => (await stateOf(r.data.id))?.state === 'idle');
  t.ws.send(JSON.stringify({ t: 'i', d: 'Yes, I trust this folder\r' }));
  await t.until(() => flat(t.out()).includes('ECHO:Yes, I trust this folder'));
  await sleep(300);
  assert.equal((await stateOf(r.data.id))?.state, 'idle');
  await call('POST', `/api/sessions/${r.data.id}/stop`, {});
  await t.until(() => t.exit() !== null);
  t.ws.close();
});

test('vários agentes: cópia isolada, estados pelos hooks, merge e integração', async () => {
  // A: no repo principal
  const a = await call('POST', '/api/sessions', { kind: 'free', projectId: 'Demo', agent: 'fake', profile: 'a', isolation: 'repo' });
  assert.equal(a.status, 200, JSON.stringify(a.data));
  assert.equal(a.data.branch, 'main');

  // B: em paralelo, numa cópia isolada
  const b = await call('POST', '/api/sessions', { kind: 'task', projectId: 'Demo', taskFile: '001-pronta.md', agent: 'fake', profile: 'a', isolation: 'worktree' });
  assert.equal(b.status, 200, JSON.stringify(b.data));
  const wt = b.data.worktree;
  assert.equal(b.data.isolation, 'worktree');
  assert.equal(wt.branch, 'orch/001-pronta');
  assert.equal(wt.baseBranch, 'main');
  assert.equal(b.data.cwd, path.join(root, 'dev', '.worktrees', 'Demo', '001-pronta'));
  assert.ok(existsSync(path.join(b.data.cwd, 'tasks', '001-pronta.md')), 'a cópia tem o conteúdo do repo');
  assert.equal(git(b.data.cwd, 'rev-parse', '--abbrev-ref', 'HEAD'), 'orch/001-pronta');

  const tb = openTerm(b.data.id);
  await tb.opened;
  await tb.until(() => flat(tb.out()).includes('CC='));
  assert.ok(flat(tb.out()).includes('isolated copy'), 'primeira mensagem avisa da cópia');
  assert.ok(flat(tb.out()).includes('Do not commit, merge or push without an explicit request'), 'o agente não faz commit sozinho');

  const proj = await call('GET', '/api/projects/Demo');
  assert.equal(proj.data.running.length, 2);
  assert.equal(proj.data.mainBusy, a.data.id);

  // outro agente no repo principal, ao lado do A: permitido, e é avisado de que partilha a pasta e o branch
  const shared = await call('POST', '/api/preview', { kind: 'free', projectId: 'Demo', agent: 'fake', profile: 'a' });
  assert.equal(shared.status, 200, JSON.stringify(shared.data));
  assert.equal(shared.data.isolation, 'repo', 'por omissão vai para o repo principal, mesmo ocupado');
  assert.match(shared.data.firstMessage, /same folder and branch/);
  const d = await call('POST', '/api/sessions', { kind: 'free', projectId: 'Demo', agent: 'fake', profile: 'a', isolation: 'repo' });
  assert.equal(d.status, 200, JSON.stringify(d.data));
  assert.equal(d.data.cwd, repo);
  await call('POST', `/api/sessions/${d.data.id}/stop`, {});
  await waitFor('D terminada', async () => (await sessions()).find((s) => s.id === d.data.id && s.status !== 'running'));

  // estados: o hook escreve, o servidor lê
  fireHook(b.data.id, { hook_event_name: 'Notification', message: 'Claude needs your permission to use Bash' });
  const needs = await waitFor('precisa de ti', async () => (await sessions()).find((s) => s.id === b.data.id && s.activity?.state === 'needs'));
  assert.match(needs.activity.message, /permission/);
  // responder no terminal volta a "a trabalhar"
  tb.ws.send(JSON.stringify({ t: 'i', d: 'x\r' }));
  await waitFor('a trabalhar', async () => (await sessions()).find((s) => s.id === b.data.id && s.activity?.state === 'working'));
  // o servidor grava "working" no activity.json de forma assíncrona; o hook seguinte não pode chegar antes dessa escrita
  const activityFile = path.join(root, '.state', 'sessions', b.data.id, 'activity.json');
  await waitFor('activity.json com working', async () => {
    try {
      return JSON.parse(readFileSync(activityFile, 'utf8')).state === 'working';
    } catch {
      return false;
    }
  });
  fireHook(b.data.id, { hook_event_name: 'Stop' });
  await waitFor('à espera', async () => (await sessions()).find((s) => s.id === b.data.id && s.activity?.state === 'idle'));

  // o "agente" faz um commit na cópia e termina
  writeFileSync(path.join(b.data.cwd, 'novo.txt'), 'feito na cópia\n');
  git(b.data.cwd, 'add', 'novo.txt');
  git(b.data.cwd, 'commit', '-q', '-m', 'trabalho da cópia');
  await call('POST', `/api/sessions/${b.data.id}/stop`, {});
  await tb.until(() => tb.exit() !== null);
  tb.ws.close();

  const info = await call('GET', `/api/sessions/${b.data.id}/worktree`);
  assert.equal(info.data.commits.length, 1);
  assert.equal(info.data.merged, false);
  assert.match(info.data.diffStat, /novo\.txt/);

  await call('POST', `/api/sessions/${a.data.id}/stop`, {});
  await waitFor('A terminada', async () => (await sessions()).find((s) => s.id === a.data.id && s.status !== 'running'));

  const merged = await call('POST', `/api/sessions/${b.data.id}/merge`, {});
  assert.equal(merged.status, 200, JSON.stringify(merged.data));
  assert.ok(existsSync(path.join(repo, 'novo.txt')), 'merge trouxe o ficheiro para o repo principal');
  assert.equal((await call('GET', `/api/sessions/${b.data.id}/worktree`)).data.merged, true);

  const removed = await call('POST', `/api/sessions/${b.data.id}/worktree/remove`, {});
  assert.equal(removed.status, 200, JSON.stringify(removed.data));
  assert.ok(!existsSync(b.data.cwd), 'cópia apagada');
  assert.notEqual(spawnSync('git', ['-C', repo, 'rev-parse', '--verify', '--quiet', 'refs/heads/orch/001-pronta']).status, 0, 'branch apagado');

  // C: outra cópia, com trabalho por integrar → agente de integração no repo principal
  const c = await call('POST', '/api/sessions', { kind: 'free', projectId: 'Demo', agent: 'fake', profile: 'a', isolation: 'worktree' });
  assert.equal(c.status, 200, JSON.stringify(c.data));
  writeFileSync(path.join(c.data.cwd, 'outro.txt'), 'x\n');
  git(c.data.cwd, 'add', 'outro.txt');
  git(c.data.cwd, 'commit', '-q', '-m', 'outro');
  const early = await call('POST', `/api/sessions/${c.data.id}/integrate`, { mode: 'browser' });
  assert.equal(early.status, 409, 'não integra enquanto o agente da cópia corre');
  await call('POST', `/api/sessions/${c.data.id}/stop`, {});
  await waitFor('C terminada', async () => (await sessions()).find((s) => s.id === c.data.id && s.status !== 'running'));

  const integ = await call('POST', `/api/sessions/${c.data.id}/integrate`, { mode: 'browser' });
  assert.equal(integ.status, 200, JSON.stringify(integ.data));
  assert.equal(integ.data.kind, 'integrate');
  assert.equal(integ.data.cwd, repo);
  const ti = openTerm(integ.data.id);
  await ti.until(() => flat(ti.out()).includes('CC='));
  assert.ok(flat(ti.out()).includes(`Integrate branch ${c.data.worktree.branch} into main`), flat(ti.out()));
  await call('POST', `/api/sessions/${integ.data.id}/stop`, {});
  await ti.until(() => ti.exit() !== null);
  ti.ws.close();

  // apagar uma cópia com commits por integrar exige force
  const refuse = await call('POST', `/api/sessions/${c.data.id}/worktree/remove`, {});
  assert.equal(refuse.status, 409);
  const forced = await call('POST', `/api/sessions/${c.data.id}/worktree/remove`, { force: true });
  assert.equal(forced.status, 200, JSON.stringify(forced.data));
  assert.ok(!existsSync(c.data.cwd));
});

test('janela externa (só com ORCH_TEST_EXTERNAL=1)', { skip: process.env.ORCH_TEST_EXTERNAL !== '1' }, async () => {
  const r = await call('POST', '/api/agents/fake/profiles/a/login', { mode: 'external' });
  assert.equal(r.status, 200, JSON.stringify(r.data));
  const deadline = Date.now() + 20000;
  let s: any;
  while (Date.now() < deadline) {
    await new Promise((res) => setTimeout(res, 1000));
    s = (await call('GET', '/api/sessions')).data.find((x: any) => x.id === r.data.id);
    if (s.status !== 'running') break;
  }
  assert.equal(s.status, 'ended', JSON.stringify(s));
  assert.equal(s.exitCode, 0);
});
