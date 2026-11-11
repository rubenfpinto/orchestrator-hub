'use strict';
/* Orchestrator — interface (JavaScript simples, sem passo de compilação). */

// ------------------------------------------------------------------ língua

/** Língua da interface: vem do settings.json (campo "language"), através de /api/state. */
let LANG = 'en';
/** O texto na língua actual: tr('inglês', 'português'). */
const tr = (en, pt) => (LANG === 'pt' ? pt : en);
const locale = () => (LANG === 'pt' ? 'pt-PT' : 'en-GB');
const LANGUAGES = [
  ['en', 'EN', 'English'],
  ['pt', 'PT', 'Português'],
];

/** Textos fixos do index.html (barra lateral). */
function staticTexts() {
  return {
    'nav.home': tr('Home', 'Início'),
    'nav.sessions': tr('Sessions', 'Sessões'),
    'nav.agents': tr('Agents and profiles', 'Agentes e perfis'),
    'nav.projects': tr('Projects', 'Projectos'),
  };
}

function applyStaticTexts() {
  document.documentElement.lang = LANG === 'pt' ? 'pt-PT' : 'en';
  const texts = staticTexts();
  for (const el of document.querySelectorAll('[data-text]')) el.textContent = texts[el.dataset.text] ?? '';
  $('#add-project').title = tr('Add project', 'Adicionar projecto');
  const sw = $('#lang-switch');
  sw.setAttribute('aria-label', tr('Language', 'Língua'));
  sw.replaceChildren(
    ...LANGUAGES.map(([code, short, name]) =>
      h('button', { class: `small${code === LANG ? ' active' : ''}`, title: name, 'aria-pressed': code === LANG ? 'true' : 'false', onclick: () => setLanguage(code) }, short),
    ),
  );
}

async function setLanguage(code) {
  if (code === LANG) return;
  try {
    await api('PUT', '/api/settings/language', { language: code });
    store.meta = await api('GET', '/api/state');
    LANG = store.meta.settings.language;
    applyStaticTexts();
    render();
  } catch (e) {
    toast(e.message, true);
  }
}

// ------------------------------------------------------------------ utilitários

const $ = (sel, el = document) => el.querySelector(sel);

/** Cria elementos: h('div', {class: 'x', onclick: fn}, 'texto', outroElemento). O texto é sempre escapado. */
function h(tag, attrs, ...children) {
  const el = document.createElement(tag);
  for (const [k, v] of Object.entries(attrs || {})) {
    if (v === undefined || v === null || v === false) continue;
    if (k.startsWith('on') && typeof v === 'function') el.addEventListener(k.slice(2), v);
    else if (k === 'html') el.innerHTML = v;
    else if (v === true) el.setAttribute(k, '');
    else el.setAttribute(k, String(v));
  }
  for (const c of children.flat(Infinity)) {
    if (c === null || c === undefined || c === false) continue;
    el.append(c instanceof Node ? c : String(c));
  }
  return el;
}

async function api(method, url, body) {
  const res = await fetch(url, {
    method,
    headers: body !== undefined ? { 'Content-Type': 'application/json' } : {},
    body: body !== undefined ? JSON.stringify(body) : undefined,
  });
  const data = await res.json().catch(() => ({}));
  if (!res.ok) throw new Error(data.error || `${res.status} ${res.statusText}`);
  return data;
}

const md = (text) => DOMPurify.sanitize(marked.parse(text || '', { gfm: true }));
const enc = encodeURIComponent;

let toastTimer;
function toast(msg, isErr = false) {
  const t = $('#toast');
  t.textContent = msg;
  t.className = isErr ? 'err' : '';
  t.hidden = false;
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => (t.hidden = true), isErr ? 9000 : 4000);
}

function fmtDate(iso) {
  if (!iso) return '';
  return new Date(iso).toLocaleString(locale(), { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit' });
}

const fmtInt = (n) => n.toLocaleString(locale());

function openDialog(...content) {
  const d = $('#dialog');
  $('#dialog-body').replaceChildren(...content);
  if (!d.open) d.showModal();
}
const closeDialog = () => $('#dialog').close();

/** Botão que pede um segundo clique antes de fazer algo que não se desfaz (sem diálogos do browser). */
function confirmButton(label, confirmLabel, action, cls = 'danger') {
  let armed = false;
  const b = h('button', {
    class: cls,
    onclick: async () => {
      if (!armed) {
        armed = true;
        b.textContent = confirmLabel;
        setTimeout(() => {
          armed = false;
          b.textContent = label;
        }, 5000);
        return;
      }
      b.disabled = true;
      try {
        await action();
      } finally {
        b.disabled = false;
      }
    },
  }, label);
  return b;
}

// ------------------------------------------------------------------ estados

/** Classe e texto de cada estado de sessão. */
function stateInfo(k) {
  const states = {
    working: ['info', tr('working', 'a trabalhar')],
    needs: ['needs', tr('needs you', 'precisa de ti')],
    idle: ['idle', tr('waiting for you', 'à espera de ti')],
    starting: ['info', tr('starting', 'a arrancar')],
    running: ['info', tr('running', 'a correr')],
    ended: ['', tr('ended', 'terminada')],
    interrupted: ['warn', tr('interrupted', 'interrompida')],
    failed: ['err failed', tr('failed', 'falhou')],
  };
  return states[k] ?? ['', k];
}

/** Estado a mostrar: nas sessões a correr vem dos hooks do agente (quando os há). */
function stateOf(s) {
  if (s.status !== 'running') return s.status;
  if (s.activity) return s.activity.state;
  return s.hooks ? 'starting' : 'running';
}

function statePill(s) {
  const k = stateOf(s);
  const [cls, label] = stateInfo(k);
  const tip = s.activity?.message || (k === 'idle' ? tr('Its turn is over and it is waiting for a new instruction.', 'Acabou a sua vez e está à espera de nova instrução.') : null);
  return h('span', { class: `pill ${cls}`, title: tip }, k === 'working' ? h('span', { class: 'spin' }) : null, label);
}

const waitingForMe = (s) => s.status === 'running' && (s.activity?.state === 'needs' || s.activity?.state === 'idle');

/** Estados das tasks: o valor fica como está no ficheiro (é o que a app lê); só o texto muda com a língua. */
const TASK_PILL = { pronta: 'ok', 'por-detalhar': 'warn', bloqueada: 'err' };
function taskStatusLabel(s) {
  const labels = { pronta: tr('ready', 'pronta'), 'por-detalhar': tr('to be detailed', 'por detalhar'), bloqueada: tr('blocked', 'bloqueada') };
  return labels[s] ?? s;
}
const taskPill = (s) => h('span', { class: `pill ${TASK_PILL[s] ?? ''}`, title: s }, taskStatusLabel(s));
const modeLabel = (m) => (m === 'external' ? tr('external window', 'janela externa') : 'browser');

function accountLine(agentId, profileId) {
  const a = store.accounts?.[`${agentId}/${profileId}`];
  if (!a) return null;
  if (a.error) return h('span', { class: 'note', title: a.error }, tr('could not read the account', 'não consegui ver a conta'));
  if (a.loggedIn === false) return h('span', { style: 'color:var(--warn)' }, tr('not logged in', 'sem login'));
  return h('span', { title: [a.orgName, a.plan].filter(Boolean).join(' · ') }, a.email || a.orgName || tr('logged in', 'com login'));
}

// ------------------------------------------------------------------ estado global

const store = { meta: null, projects: [], sessions: [], accounts: null };
let cleanup = null; // corre ao sair da vista actual (ex.: fechar o terminal)
let onRefresh = null; // a vista actual pode actualizar partes dela quando chegam dados novos
let accountWatchers = []; // formulários abertos que mostram a conta do perfil escolhido

async function refreshLists() {
  const [projects, sessions] = await Promise.all([api('GET', '/api/projects'), api('GET', '/api/sessions')]);
  store.projects = projects;
  store.sessions = sessions;
  renderSidebar();
}

async function loadAccounts(refresh = false) {
  try {
    store.accounts = await api(refresh ? 'POST' : 'GET', refresh ? '/api/accounts/refresh' : '/api/accounts', refresh ? {} : undefined);
  } catch {
    store.accounts = {};
  }
}

// ------------------------------------------------------------------ projectos arquivados

/** Mostrar ou não os arquivados (fica guardado neste browser). */
let showArchived = (() => {
  try {
    return localStorage.getItem('orch.showArchived') === '1';
  } catch {
    return false;
  }
})();

function setShowArchived(v) {
  showArchived = v;
  try {
    localStorage.setItem('orch.showArchived', v ? '1' : '0');
  } catch {
    /* sem armazenamento: fica só nesta página */
  }
  renderSidebar();
  if (location.hash === '' || location.hash === '#/') render();
}

/** Projectos a mostrar: os arquivados só com "mostrar arquivados" (ou se tiverem agentes a correr). */
function visibleProjects() {
  return store.projects.filter((p) => !p.archived || showArchived || p.running?.length);
}

function archivedToggle() {
  const n = store.projects.filter((p) => p.archived).length;
  if (!n) return null;
  return h('button', { class: 'small link-btn', onclick: () => setShowArchived(!showArchived) }, showArchived ? tr('Hide archived', 'Esconder arquivados') : tr(`Show archived (${n})`, `Mostrar arquivados (${n})`));
}

function renderSidebar() {
  const route = location.hash;
  const list = $('#project-list');
  const toggle = archivedToggle();
  list.replaceChildren(
    ...visibleProjects().map((p) => {
      const mine = store.sessions.filter((s) => s.status === 'running' && s.projectId === p.id);
      const dotCls = mine.some((s) => s.activity?.state === 'needs') ? 'warn' : mine.some(waitingForMe) ? 'ok' : mine.length ? 'info' : null;
      return h('li', {},
        h('a', { href: `#/p/${enc(p.id)}`, class: [route.startsWith(`#/p/${enc(p.id)}`) ? 'active' : '', p.archived ? 'archived' : ''].join(' ').trim() || null, title: p.archived ? tr('Archived', 'Arquivado') : null },
          dotCls ? h('span', { class: `dot ${dotCls}`, title: tr(`${mine.length} agent(s)`, `${mine.length} agente(s)`) }) : null,
          p.name,
          h('span', { class: 'meta' }, mine.length > 1 ? tr(`${mine.length} ag.`, `${mine.length} ag.`) : p.taskCount ? String(p.taskCount) : ''),
        ),
      );
    }),
  );
  if (!store.projects.length) list.append(h('li', { class: 'note', style: 'padding:6px 8px' }, tr('No projects registered.', 'Nenhum projecto registado.')));
  if (toggle) list.append(h('li', { style: 'padding:4px 8px' }, toggle));

  const running = store.sessions.filter((s) => s.status === 'running' && s.kind !== 'login');
  const waiting = running.filter(waitingForMe).length;
  const badge = $('#running-count');
  badge.hidden = !running.length;
  badge.textContent = waiting ? `${waiting}/${running.length}` : String(running.length);
  badge.className = `count ${waiting ? 'warn' : ''}`;
  badge.title = waiting ? tr(`${waiting} waiting for you out of ${running.length} running`, `${waiting} à tua espera de ${running.length} a correr`) : tr(`${running.length} running`, `${running.length} a correr`);
  document.title = waiting ? `(${waiting}) Orchestrator` : 'Orchestrator';

  for (const a of document.querySelectorAll('[data-nav]')) {
    const n = a.dataset.nav;
    a.classList.toggle('active', (n === 'home' && (route === '' || route === '#/')) || route.startsWith(`#/${n}`));
  }
}

// ------------------------------------------------------------------ router

async function render() {
  if (cleanup) cleanup();
  cleanup = null;
  onRefresh = null;
  accountWatchers = [];
  const main = $('#main');
  main.className = '';
  const parts = location.hash.replace(/^#\/?/, '').split('/').map(decodeURIComponent);
  renderSidebar();
  try {
    if (parts[0] === 'p' && parts[1] && parts[2] === 't' && parts[3]) await viewTask(main, parts[1], parts[3]);
    else if (parts[0] === 'p' && parts[1]) await viewProject(main, parts[1], parts[2] || 'tasks');
    else if (parts[0] === 's' && parts[1]) await viewTerminal(main, parts[1]);
    else if (parts[0] === 'sessions') viewSessions(main);
    else if (parts[0] === 'agents') await viewAgents(main);
    else viewHome(main);
  } catch (e) {
    main.replaceChildren(h('div', { class: 'err-box' }, e.message));
  }
}

// ------------------------------------------------------------------ início

function viewHome(main) {
  const draw = () => {
    const running = store.sessions.filter((s) => s.status === 'running' && s.kind !== 'login');
    const devRoot = store.meta.settings.devRoot;
    main.replaceChildren(
      h('div', { class: 'page-head' },
        h('div', { class: 'grow' }, h('h1', {}, tr('Home', 'Início')), h('div', { class: 'sub' }, tr(`Projects in ${devRoot}`, `Projectos em ${devRoot}`))),
      ),
      h('div', { class: 'stack' },
        usageTodayCard(),
        h('section', { class: 'card' },
          h('h2', {}, tr('Running agents', 'Agentes a correr')),
          running.length ? sessionTable(running, true) : h('div', { class: 'note' }, tr('No agents running. Open a project to launch one.', 'Nenhum agente a correr. Abra um projecto para lançar um.')),
        ),
        h('section', { class: 'card' },
          h('div', { class: 'row', style: 'justify-content:space-between;margin-bottom:10px' }, h('h2', { style: 'margin:0' }, tr('Projects', 'Projectos')), archivedToggle()),
          store.projects.length
            ? h('table', {},
                h('tr', {}, h('th', {}, tr('Project', 'Projecto')), h('th', {}, 'Tasks'), h('th', {}, tr('Agents', 'Agentes')), h('th', {}, tr('Repository', 'Repo'))),
                visibleProjects().map((p) =>
                  h('tr', { class: `click${p.archived ? ' archived' : ''}`, onclick: () => (location.hash = `#/p/${enc(p.id)}`) },
                    h('td', {}, p.name, p.archived ? h('span', { class: 'pill', style: 'margin-left:8px' }, tr('archived', 'arquivado')) : null),
                    h('td', {}, String(p.taskCount)),
                    h('td', {}, p.running.length ? String(p.running.length) : ''),
                    h('td', {}, h('code', {}, p.repoPath)),
                  ),
                ),
              )
            : h('div', { class: 'empty' }, tr(`No projects yet. Use the + in the sidebar to add a folder from ${devRoot}.`, `Ainda não há projectos. Use o + na barra lateral para adicionar uma pasta de ${devRoot}.`)),
        ),
      ),
    );
  };
  draw();
  onRefresh = draw;
}

function usageTodayCard() {
  const today = new Date().toDateString();
  const list = store.sessions.filter((s) => s.usage && new Date(s.createdAt).toDateString() === today);
  if (!list.length) return null;
  const byProfile = new Map();
  for (const s of list) {
    const k = `${s.agent} / ${s.profile}`;
    byProfile.set(k, [...(byProfile.get(k) ?? []), s]);
  }
  const rows = [...byProfile.entries()].map(([k, ss]) => {
    const { total, conversations } = sumUsage(ss);
    return h('tr', {},
      h('td', {}, k),
      h('td', { title: usageTitle(total) }, fmtTok(freshTokens(total))),
      h('td', {}, fmtTok(total.cacheRead)),
      h('td', {}, String(conversations)),
    );
  });
  return h('section', { class: 'card' },
    h('h2', {}, tr('Usage today', 'Uso hoje')),
    h('table', {}, h('tr', {}, h('th', {}, tr('Profile', 'Perfil')), h('th', {}, tr('New tokens', 'Tokens novos')), h('th', {}, tr('Cache reads', 'Lidos da cache')), h('th', {}, tr('Conversations', 'Conversas'))), rows),
    h('p', { class: 'note' },
      tr(
        'Only sessions launched by the application (Claude Code). "New" = uncached input + cache writes + output, which weighs most on the plan; cache reads count much less.',
        'Só das sessões lançadas pela app (Claude Code). "Novos" = entrada sem cache + escrita na cache + saída, o que mais pesa no plano; os lidos da cache contam muito menos.',
      ),
    ),
  );
}

// ------------------------------------------------------------------ projecto

const sessionLabel = (s) => s.title.replace(/^[^·]+· /, '');

function projectAgentsCard(projectId) {
  const card = h('section', { class: 'card' });
  const draw = () => {
    const list = store.sessions.filter((s) => s.projectId === projectId && s.status === 'running');
    card.replaceChildren(
      h('h2', {}, tr(`Agents in this project (${list.length})`, `Agentes neste projecto (${list.length})`)),
      list.length
        ? h('div', { class: 'mini-list' },
            list.map((s) =>
              h('div', { class: 'mini' },
                h('div', { class: 'grow' },
                  h('div', {}, sessionLabel(s)),
                  h('div', { class: 'note' }, [s.isolation === 'worktree' ? tr(`copy ${s.worktree?.branch}`, `cópia ${s.worktree?.branch}`) : tr('main repository', 'repo principal'), modeLabel(s.mode)].join(' · ')),
                ),
                statePill(s),
                s.mode === 'browser' ? h('button', { class: 'small', onclick: () => (location.hash = `#/s/${s.id}`) }, tr('Open', 'Abrir')) : null,
              ),
            ),
          )
        : h('div', { class: 'note' }, tr('No agents working in this project.', 'Nenhum agente a trabalhar neste projecto.')),
    );
  };
  draw();
  return { card, draw };
}

/** Página da lista de tasks de cada projecto, para voltar à mesma depois de abrir uma task. */
const taskPages = new Map();

function taskTable(p) {
  const perPage = store.meta.settings.tasksPerPage || 20;
  const pages = Math.max(1, Math.ceil(p.tasks.length / perPage));
  const card = h('div', { class: 'card' });
  const draw = () => {
    const page = Math.min(taskPages.get(p.id) ?? 1, pages);
    const first = (page - 1) * perPage;
    const shown = p.tasks.slice(first, first + perPage);
    const go = (n) => {
      taskPages.set(p.id, n);
      draw();
    };
    const from = first + 1;
    const to = first + shown.length;
    card.replaceChildren(
      h('table', {},
        h('tr', {}, h('th', {}, 'ID'), h('th', {}, 'Task'), h('th', {}, tr('Status', 'Estado')), h('th', {}, tr('Priority', 'Prioridade')), h('th', {}, '')),
        shown.map((t) =>
          h('tr', { class: 'click', onclick: () => (location.hash = `#/p/${enc(p.id)}/t/${enc(t.file)}`) },
            h('td', {}, t.id), h('td', {}, t.title), h('td', {}, taskPill(t.status)), h('td', {}, t.priority),
            h('td', { class: 'actions' }, h('span', { class: 'note' }, t.status === 'por-detalhar' ? tr('open to detail →', 'abrir para detalhar →') : tr('open to launch →', 'abrir para lançar →'))),
          ),
        ),
      ),
      pages > 1
        ? h('div', { class: 'pager' },
            h('button', { class: 'small', disabled: page === 1, onclick: () => go(page - 1) }, tr('‹ Previous', '‹ Anterior')),
            h('span', { class: 'note' }, tr(`Page ${page} of ${pages} · ${from}–${to} of ${p.tasks.length}`, `Página ${page} de ${pages} · ${from}–${to} de ${p.tasks.length}`)),
            h('button', { class: 'small', disabled: page === pages, onclick: () => go(page + 1) }, tr('Next ›', 'Seguinte ›')),
          )
        : null,
    );
  };
  draw();
  return card;
}

async function viewProject(main, id, tab) {
  const p = await api('GET', `/api/projects/${enc(id)}`);
  const tabs = [
    ['tasks', `Tasks (${p.tasks.length})`],
    ['context', tr('Context', 'Contexto')],
    ['roadmap', 'Roadmap'],
    ['sessions', tr('Sessions', 'Sessões')],
  ];
  let body;
  if (tab === 'context') body = p.context ? h('div', { class: 'md card', html: md(p.context) }) : h('div', { class: 'empty' }, tr('This repository has no CONTEXT.md yet.', 'Este repo ainda não tem CONTEXT.md.'));
  else if (tab === 'roadmap') body = p.roadmap ? h('div', { class: 'md card', html: md(p.roadmap) }) : h('div', { class: 'empty' }, tr('This repository has no ROADMAP.md yet.', 'Este repo ainda não tem ROADMAP.md.'));
  else if (tab === 'sessions') {
    const list = store.sessions.filter((s) => s.projectId === id);
    body = list.length ? h('div', { class: 'card' }, sessionTable(list)) : h('div', { class: 'empty' }, tr('There have been no sessions in this project yet.', 'Ainda não houve sessões neste projecto.'));
  } else {
    const folder = h('code', {}, `${p.docsDir ? `${p.docsDir.replace(/\//g, '\\')}\\` : ''}tasks\\`);
    body = p.tasks.length
      ? taskTable(p)
      : h('div', { class: 'empty' },
          tr('No pending tasks in ', 'Sem tasks pendentes em '), folder,
          tr('. Use "New agent" on the right for a session without a task.', '. Use "Novo agente" à direita para uma sessão sem task.'),
        );
  }

  const changes = p.git.changes;
  const gitLine = p.git.isRepo
    ? `branch ${p.git.branch} · ${changes ? tr(`${changes} uncommitted change(s)`, `${changes} alteração(ões) por commitar`) : tr('no uncommitted changes', 'sem alterações por commitar')}`
    : tr('not a git repository', 'não é um repositório git');
  const agents = projectAgentsCard(id);
  onRefresh = agents.draw;

  main.replaceChildren(
    h('div', { class: 'page-head' },
      h('div', { class: 'grow' },
        h('h1', {}, p.name, p.archived ? h('span', { class: 'pill', style: 'margin-left:10px;vertical-align:middle' }, tr('archived', 'arquivado')) : null),
        h('div', { class: 'sub' }, h('code', {}, p.repoPath), ' · ', gitLine),
      ),
      h('button', {
        title: p.archived
          ? tr('Shows it again in the sidebar and on the home page', 'Volta a aparecer na barra lateral e no Início')
          : tr('Hides it from the sidebar and the home page; it stays registered and can be restored', 'Sai da barra lateral e do Início; continua registado e pode ser reposto'),
        onclick: async () => {
          try {
            await api('PUT', `/api/projects/${enc(id)}`, { archived: !p.archived });
            await refreshLists();
            toast(p.archived ? tr('Project restored.', 'Projecto reposto.') : tr('Project archived. It is under "Show archived".', 'Projecto arquivado. Está em "Mostrar arquivados".'));
            render();
          } catch (e) {
            toast(e.message, true);
          }
        },
      }, p.archived ? tr('Unarchive', 'Desarquivar') : tr('Archive', 'Arquivar')),
    ),
    h('div', { class: 'grid-2' },
      h('div', {},
        h('nav', { class: 'tabs' }, tabs.map(([k, label]) => h('a', { href: `#/p/${enc(id)}/${k}`, class: k === tab ? 'active' : null }, label))),
        body,
      ),
      h('div', { class: 'stack' }, agents.card, h('section', { class: 'card' }, launchForm(p, null))),
    ),
  );
}

// ------------------------------------------------------------------ task

async function viewTask(main, projectId, file) {
  const [p, t] = await Promise.all([api('GET', `/api/projects/${enc(projectId)}`), api('GET', `/api/projects/${enc(projectId)}/tasks/${enc(file)}`)]);
  const meta = ['priority', 'type', 'area', 'updated'].filter((k) => t.meta[k]).map((k) => h('span', { class: 'pill' }, `${k}: ${t.meta[k]}`));
  const agents = projectAgentsCard(projectId);
  onRefresh = agents.draw;
  main.replaceChildren(
    h('div', { class: 'crumbs' }, h('a', { href: `#/p/${enc(projectId)}` }, p.name), ' / tasks / ', file),
    h('div', { class: 'page-head' }, h('div', { class: 'grow' }, h('h1', {}, t.id ? `${t.id} · ${t.title}` : t.title))),
    h('div', { class: 'grid-2' },
      h('div', { class: 'card' }, h('div', { class: 'meta-row' }, taskPill(t.status), meta), h('div', { class: 'md', html: md(t.body) })),
      h('div', { class: 'stack' }, h('section', { class: 'card' }, launchForm(p, t)), agents.card),
    ),
  );
}

// ------------------------------------------------------------------ formulário de lançamento

/** Formulário de lançamento: com task (página da task) ou sem task (página do projecto). */
function launchForm(project, task) {
  const agents = store.meta.agents;
  const saved = task?.assignment;
  // Uma task por-detalhar não se executa: o formulário passa a lançar um agente que a detalha.
  const detail = task && task.status === 'por-detalhar';
  const mainBusy = project.mainBusy ? store.sessions.find((s) => s.id === project.mainBusy) : null;

  const pick = (want, list, fallback) => (list.some((x) => x.id === want) ? want : fallback);
  const agentId = pick(saved?.agent ?? project.defaultAgent, agents, agents.find((a) => a.installed)?.id ?? agents[0]?.id);

  const agentSel = h('select', {}, agents.map((a) => h('option', { value: a.id, selected: a.id === agentId }, a.label + (a.installed ? '' : tr(' (not installed)', ' (não instalado)')))));
  const profileSel = h('select', {});
  const modelSel = h('select', {});
  const effortSel = h('select', {});
  const defaultsNote = h('div', { class: 'note', style: 'margin:-6px 0 12px' });
  const status = h('div');
  let modelsInfo = null; // o que /api/models devolveu para o agente e perfil escolhidos
  let wantModel = '';
  let wantEffort = '';
  const byDefault = tr('Default', 'Por omissão');

  const modelOpt = (value) => modelsInfo?.models.find((m) => m.value === value) ?? null;
  /** Opção do modelo que "por omissão" usa (pode não estar na lista, se for um nome completo). */
  const defaultModelOpt = () => (modelsInfo?.defaultModel ? modelOpt(modelsInfo.defaultModel.value) : null);

  function fillEfforts() {
    const a = agents.find((x) => x.id === agentSel.value);
    const chosen = modelSel.value ? modelOpt(modelSel.value) : defaultModelOpt();
    const efforts = chosen?.efforts?.length ? chosen.efforts : a.efforts;
    const def = modelSel.value ? chosen?.defaultEffort : (modelsInfo?.defaultEffort ?? chosen?.defaultEffort);
    const keep = effortSel.value || wantEffort;
    effortSel.replaceChildren(
      h('option', { value: '', title: def ? tr(`from: ${def.from}`, `vem de: ${def.from}`) : '' }, def ? `${byDefault} (${def.value})` : byDefault),
      ...efforts.map((e) => h('option', { value: e, selected: e === keep }, e)),
    );
    effortSel.disabled = !efforts.length;
    const dm = modelsInfo?.defaultModel;
    const parts = [];
    if (!modelSel.value) {
      parts.push(
        dm
          ? tr(`model ${dm.label} (${dm.from})`, `modelo ${dm.label} (${dm.from})`)
          : modelsInfo?.source === 'catalog'
            ? tr('model: the one Claude Code selects for this account', 'modelo: o que o Claude Code escolher para esta conta')
            : null,
      );
    }
    if (!effortSel.value && def) parts.push(`effort ${def.value} (${def.from})`);
    const shown = parts.filter(Boolean);
    defaultsNote.textContent = shown.length ? `${byDefault}: ${shown.join(' · ')}` : '';
  }

  async function fillModels() {
    const a = agents.find((x) => x.id === agentSel.value);
    const profile = profileSel.value;
    modelsInfo = null;
    const render = () => {
      const list = modelsInfo?.models ?? a.models.map((m) => ({ value: m, label: m, older: false, note: null }));
      const keep = modelSel.value || wantModel;
      const opt = (m) => h('option', { value: m.value, selected: m.value === keep }, m.note ? `${m.label} — ${m.note}` : m.label);
      const dm = modelsInfo?.defaultModel;
      const main = list.filter((m) => !m.older);
      const older = list.filter((m) => m.older);
      const extra = keep && !list.some((m) => m.value === keep) ? [h('option', { value: keep, selected: true }, keep)] : [];
      modelSel.replaceChildren(
        h('option', { value: '' }, dm ? `${byDefault} (${dm.label})` : byDefault),
        ...main.map(opt),
        ...extra,
        older.length ? h('optgroup', { label: tr('Earlier models', 'Modelos anteriores') }, older.map(opt)) : '',
      );
      fillEfforts();
    };
    render();
    if (!profile) return;
    try {
      const info = await api('POST', '/api/models', { agent: a.id, profile, projectId: project.id });
      if (agentSel.value !== a.id || profileSel.value !== profile) return; // entretanto mudou
      modelsInfo = info;
      render();
    } catch {
      /* fica a lista do agents.json */
    }
  }

  function fillAgent(first) {
    const a = agents.find((x) => x.id === agentSel.value);
    const keepSaved = first && saved && saved.agent === a.id;
    // A última escolha nesta task ganha; depois, o predefinido do agente; o defaultProfile do projecto é escrito ao registá-lo.
    const wantProfile = keepSaved ? saved.profile : a.defaultProfile ?? (project.defaultAgent === a.id ? project.defaultProfile : null);
    profileSel.replaceChildren(...a.profiles.map((p) => h('option', { value: p.id, selected: p.id === wantProfile }, p.label)));
    wantModel = keepSaved ? saved.model || '' : '';
    wantEffort = keepSaved ? saved.effort || '' : '';
    modelSel.value = '';
    effortSel.value = '';
    void fillModels();
    const msgs = [];
    if (!a.installed) msgs.push(h('div', { class: 'warn-box' }, tr(`${a.label} is not installed on this computer.`, `O ${a.label} não está instalado neste PC.`)));
    if (!a.profiles.length) msgs.push(h('div', { class: 'warn-box' }, tr('This agent has no profiles. Create one in Agents and profiles.', 'Este agente não tem perfis. Crie um em Agentes e perfis.')));
    status.replaceChildren(...msgs);
    updateButtons();
  }

  // Instruções: por agora só o core; as categorias aparecem quando existirem em global\stacks e global\topics.
  const cats = store.meta.categories;
  const wantCats = new Set(saved?.categories ?? project.defaultCategories);
  const catBoxes = cats.map((c) => h('input', { type: 'checkbox', value: c, checked: wantCats.has(c) }));
  const catBlock = cats.length
    ? h('div', { class: 'field' }, h('span', { class: 'note' }, tr('Instructions (core is always included)', 'Instruções (o core vai sempre)')), h('div', { class: 'checks' }, cats.map((c, i) => h('label', {}, catBoxes[i], c))))
    : null;

  const radio = (name, value, checked, disabled, label, hint) =>
    h('label', { class: disabled ? 'disabled' : null },
      h('input', { type: 'radio', name, value, checked, disabled }),
      h('span', {}, label, hint ? h('small', {}, ' ', hint) : null),
    );

  const uid = `${project.id}-${task ? task.file : 'free'}`;
  const mode = saved?.mode ?? store.meta.settings.defaultMode;
  const modeRadios = h('div', { class: 'radios' },
    radio(`mode-${uid}`, 'browser', mode === 'browser', false, tr('Terminal in the browser', 'Terminal no browser')),
    radio(`mode-${uid}`, 'external', mode === 'external', false, tr('External window', 'Janela externa'), tr('(Windows console)', '(consola do Windows)')),
  );

  const canWorktree = project.git?.isRepo;
  const branchName = project.git?.branch;
  const sharedWith = mainBusy ? sessionLabel(mainBusy) : null;
  const repoHint = branchName
    ? sharedWith
      ? tr(`(branch ${branchName}, shared with: ${sharedWith})`, `(branch ${branchName}, partilhado com: ${sharedWith})`)
      : `(branch ${branchName})`
    : sharedWith
      ? tr(`(shared with: ${sharedWith})`, `(partilhado com: ${sharedWith})`)
      : null;
  const baseName = branchName || tr('current branch', 'branch actual');
  const isoRadios = h('div', { class: 'radios' },
    radio(`iso-${uid}`, 'repo', true, false, tr('Main repository', 'Repo principal'), repoHint),
    radio(`iso-${uid}`, 'worktree', false, !canWorktree, tr('Isolated copy', 'Cópia isolada'),
      canWorktree
        ? tr(`(optional: own folder and branch orch/…, from ${baseName}; integrated at the end)`, `(opcional: pasta e branch próprios orch/…, a partir do ${baseName}; integra-se no fim)`)
        : tr('(the project does not use git)', '(o projecto não usa git)'),
    ),
  );

  // Sem task: sessão livre ou organizar o projecto (este é sempre no repo principal).
  // Sem CONTEXT.md o repo ainda não foi organizado: é isso que vem escolhido.
  const suggestOrganize = !task && !project.context;
  const kindRadios = task
    ? null
    : h('div', { class: 'radios' },
        radio(`kind-${uid}`, 'free', !suggestOrganize, false, tr('Free session', 'Sessão livre'), tr('(waits for your instructions)', '(fica à espera das tuas instruções)')),
        radio(`kind-${uid}`, 'organize', suggestOrganize, false, tr('Organise the project', 'Organizar o projecto'), tr('(proposes CONTEXT.md, tasks and clean-up; changes nothing before your approval)', '(propõe CONTEXT.md, tasks e limpeza; só mexe depois de aprovares)')),
      );
  const currentKind = () => (task ? (detail ? 'detail' : 'task') : kindRadios.querySelector('input:checked').value);

  const collect = () => ({
    kind: currentKind(),
    projectId: project.id,
    taskFile: task?.file,
    agent: agentSel.value,
    profile: profileSel.value,
    model: modelSel.value,
    effort: effortSel.value,
    categories: catBoxes.filter((b) => b.checked).map((b) => b.value),
    mode: modeRadios.querySelector('input:checked').value,
    isolation: isoRadios.querySelector('input:checked')?.value ?? 'repo',
  });

  const startLabel = () =>
    ({ task: tr('Start task', 'Iniciar task'), detail: tr('Detail', 'Detalhar'), organize: tr('Organise', 'Organizar'), free: tr('Start session', 'Iniciar sessão') })[currentKind()];
  const startBtn = h('button', { type: 'button', class: 'primary', onclick: () => start(collect()) }, startLabel());
  const previewBtn = h('button', { type: 'button', onclick: () => preview(collect()) }, tr('Preview', 'Pré-visualizar'));

  function updateButtons() {
    const a = agents.find((x) => x.id === agentSel.value);
    const ready = a.installed && a.profiles.length > 0;
    const organize = currentKind() === 'organize';
    const wtInput = isoRadios.querySelector('input[value=worktree]');
    wtInput.disabled = organize || !canWorktree;
    wtInput.parentElement.classList.toggle('disabled', wtInput.disabled);
    if (organize) isoRadios.querySelector('input[value=repo]').checked = true;
    startBtn.textContent = startLabel();
    startBtn.disabled = !ready;
    previewBtn.disabled = !ready;
  }

  async function start(input) {
    startBtn.disabled = true;
    try {
      const rec = await api('POST', '/api/sessions', input);
      await refreshLists();
      if (rec.mode === 'browser') location.hash = `#/s/${rec.id}`;
      else {
        toast(tr('Agent opened in an external window.', 'Agente aberto numa janela externa.'));
        render();
      }
    } catch (e) {
      toast(e.message, true);
      updateButtons();
    }
  }

  agentSel.addEventListener('change', () => fillAgent(false));
  kindRadios?.addEventListener('change', updateButtons);
  profileSel.addEventListener('change', () => {
    wantModel = modelSel.value;
    wantEffort = effortSel.value;
    void fillModels();
  });
  modelSel.addEventListener('change', fillEfforts);
  effortSel.addEventListener('change', fillEfforts);
  fillAgent(true);

  return h('div', {},
    h('h2', {}, detail ? tr('Detail this task', 'Detalhar esta task') : task ? tr('Launch an agent on this task', 'Lançar agente nesta task') : tr('New agent (without a task)', 'Novo agente (sem task)')),
    detail
      ? h('p', { class: 'note', style: 'margin-top:-4px' },
          tr(
            'This task is "por-detalhar". An agent explores the code and fills in the template (without changing code). Once you approve, it becomes "pronta" and can be executed.',
            'Esta task está "por-detalhar". Um agente explora o código e preenche o template (sem alterar código). Quando aprovares, passa a "pronta" e já pode ser executada.',
          ),
        )
      : null,
    suggestOrganize
      ? h('div', { class: 'warn-box', style: 'margin-bottom:12px' },
          tr(
            'This repository has no CONTEXT.md yet. The first step is "Organise the project": the agent proposes the CONTEXT.md, the ROADMAP.md and the tasks in the Orchestrator format, and changes nothing before your approval.',
            'Este repo ainda não tem CONTEXT.md. O primeiro passo é "Organizar o projecto": o agente propõe o CONTEXT.md, o ROADMAP.md e as tasks no formato do Orchestrator, e só mexe depois de aprovares.',
          ),
        )
      : null,
    kindRadios ? h('div', { class: 'field' }, h('span', { class: 'note' }, tr('What it does', 'O que faz')), kindRadios) : null,
    task && task.status === 'bloqueada' ? h('div', { class: 'warn-box', style: 'margin-bottom:12px' }, tr('Warning: this task is marked as blocked.', 'Atenção: esta task está marcada como bloqueada.')) : null,
    mainBusy
      ? h('p', { class: 'note' },
          tr(
            `An agent is already in the main repository (${sharedWith}). This one goes to the same folder and branch: both see each other's changes. The new agent is told about it.`,
            `Já há um agente no repo principal (${sharedWith}). Este fica na mesma pasta e branch: os dois vêem as alterações um do outro. O novo agente é avisado disso.`,
          ),
        )
      : null,
    status,
    h('label', { class: 'field' }, h('span', {}, tr('Agent', 'Agente')), agentSel),
    h('label', { class: 'field' }, h('span', {}, tr('Profile (account)', 'Perfil (conta)')), profileSel),
    h('div', { class: 'row-2' },
      h('label', { class: 'field' }, h('span', {}, tr('Model', 'Modelo')), modelSel),
      h('label', { class: 'field' }, h('span', {}, 'Effort'), effortSel),
    ),
    defaultsNote,
    catBlock,
    h('div', { class: 'field' }, h('span', { class: 'note' }, tr('Folder', 'Pasta')), isoRadios),
    h('div', { class: 'field' }, h('span', { class: 'note' }, tr('Where to open', 'Onde abrir')), modeRadios),
    h('div', { class: 'row', style: 'margin-top:14px' }, startBtn, previewBtn),
  );
}

async function preview(input) {
  try {
    const r = await api('POST', '/api/preview', input);
    const env = Object.entries(r.env).map(([k, v]) => `${k}=${v}`).join('\n');
    const where =
      `${modeLabel(r.mode)}\n${tr('folder', 'pasta')}: ${r.cwd}` +
      (r.worktree
        ? tr(
            `\nisolated copy on branch ${r.worktree.branch} (created on start, from the current branch)`,
            `\ncópia isolada no branch ${r.worktree.branch} (criada ao iniciar, a partir do branch actual)`,
          )
        : '');
    openDialog(
      h('h2', {}, tr('Preview', 'Pré-visualização')),
      h('p', { class: 'note' }, tr('This is what will be launched. Nothing has been created yet.', 'Isto é o que vai ser lançado. Nada foi criado ainda.')),
      h('h3', {}, tr('Where', 'Onde')),
      h('pre', { class: 'box' }, where),
      h('h3', {}, tr('Command', 'Comando')),
      h('pre', { class: 'box' }, r.command),
      env ? [h('h3', {}, tr('Profile environment variables', 'Variáveis de ambiente do perfil')), h('pre', { class: 'box' }, env)] : null,
      h('h3', {}, tr('First message', 'Primeira mensagem')),
      h('pre', { class: 'box' }, r.firstMessage),
      h('h3', {}, tr(`Instructions (${r.systemPromptParts.join(' + ') || 'none'})`, `Instruções (${r.systemPromptParts.join(' + ') || 'nenhuma'})`)),
      h('p', { class: 'note' },
        r.instructionsInFile
          ? tr('They go in a file that the first message asks the agent to read.', 'Vão num ficheiro que a primeira mensagem manda ler.')
          : tr('They go as the system prompt (--append-system-prompt).', 'Vão como system prompt (--append-system-prompt).'),
      ),
      h('pre', { class: 'box' }, r.systemPrompt || tr('(empty)', '(vazio)')),
      h('div', { class: 'dialog-actions' }, h('button', { onclick: closeDialog }, tr('Close', 'Fechar'))),
    );
  } catch (e) {
    toast(e.message, true);
  }
}

// ------------------------------------------------------------------ sessões

function sessionActions(s, compact = false) {
  const btns = [];
  const agent = store.meta.agents.find((a) => a.id === s.agent);
  const stop = (e) => e.stopPropagation();
  if (s.status === 'running') {
    if (s.mode === 'browser') btns.push(h('button', { class: 'small', 'data-action': 'open', onclick: (e) => { stop(e); location.hash = `#/s/${s.id}`; } }, tr('Open', 'Abrir')));
    btns.push(h('button', { class: 'small danger', onclick: (e) => { stop(e); stopSession(s); } }, tr('Stop', 'Terminar')));
  } else {
    if (s.mode === 'browser' && !compact) btns.push(h('button', { class: 'small', onclick: (e) => { stop(e); location.hash = `#/s/${s.id}`; } }, tr('View log', 'Ver log')));
    if (s.kind !== 'login' && agent?.installed && !s.worktreeRemoved) {
      btns.push(h('button', { class: 'small', onclick: (e) => { stop(e); resumeSession(s, 'browser'); } }, tr('Resume', 'Retomar')));
      if (!compact) btns.push(h('button', { class: 'small', onclick: (e) => { stop(e); resumeSession(s, 'external'); } }, tr('Resume outside', 'Retomar fora')));
    }
  }
  if (s.worktree && !s.worktreeRemoved && s.status !== 'running') {
    btns.push(h('button', { class: 'small primary', onclick: (e) => { stop(e); integrateDialog(s); } }, s.mergedAt ? tr('Copy…', 'Cópia…') : tr('Integrate…', 'Integrar…')));
  }
  return btns;
}

function whereLabel(s) {
  if (s.kind === 'login') return 'login';
  const main = tr('main repository', 'repo principal');
  if (!s.worktree) return s.branch ? `${main} · ${s.branch}` : main;
  const b = s.worktree.branch;
  if (s.worktreeRemoved) {
    return s.mergedAt ? tr(`copy ${b} (deleted, integrated)`, `cópia ${b} (apagada, integrada)`) : tr(`copy ${b} (deleted)`, `cópia ${b} (apagada)`);
  }
  return s.mergedAt ? tr(`copy ${b} (integrated)`, `cópia ${b} (integrada)`) : tr(`copy ${b}`, `cópia ${b}`);
}

// ------------------------------------------------------------------ tokens

function fmtTok(n) {
  if (n < 1000) return String(n);
  const sep = LANG === 'pt' ? ',' : '.';
  if (n < 1e6) return `${(n / 1e3).toFixed(n < 1e4 ? 1 : 0).replace('.', sep)} k`;
  return `${(n / 1e6).toFixed(1).replace('.', sep)} M`;
}

/** "Novos" = entrada que não veio da cache + escrita na cache + saída: é o que mais pesa no plano. */
const freshTokens = (u) => u.input + u.cacheWrite + u.output;

function usageTitle(u) {
  return [
    tr(`New input: ${fmtInt(u.input)}`, `Entrada nova: ${fmtInt(u.input)}`),
    tr(`Cache writes: ${fmtInt(u.cacheWrite)}`, `Escrita na cache: ${fmtInt(u.cacheWrite)}`),
    tr(`Cache reads (cheaper): ${fmtInt(u.cacheRead)}`, `Lida da cache (mais barata): ${fmtInt(u.cacheRead)}`),
    tr(`Output: ${fmtInt(u.output)}`, `Saída: ${fmtInt(u.output)}`),
    tr(`Model responses: ${u.messages}`, `Respostas do modelo: ${u.messages}`),
    tr(`Current context: ${fmtInt(u.context)}`, `Contexto actual: ${fmtInt(u.context)}`),
    u.model ? tr(`Model: ${u.model}`, `Modelo: ${u.model}`) : null,
  ].filter(Boolean).join('\n');
}

function usageCell(s) {
  const u = s.usage;
  if (!u) return h('span', { class: 'note' }, '—');
  return h('span', { title: usageTitle(u) }, fmtTok(freshTokens(u)), h('div', { class: 'note' }, `+ ${fmtTok(u.cacheRead)} cache`));
}

/** Soma o uso das sessões; as retomadas partilham a conversa da original, por isso conta-se cada conversa uma vez. */
function sumUsage(list) {
  const byConv = new Map();
  for (const s of list) {
    if (!s.usage) continue;
    const key = s.agentSessionId ?? s.id;
    const prev = byConv.get(key);
    if (!prev || freshTokens(s.usage) + s.usage.cacheRead > freshTokens(prev) + prev.cacheRead) byConv.set(key, s.usage);
  }
  const t = { input: 0, cacheWrite: 0, cacheRead: 0, output: 0, messages: 0, context: 0, model: null };
  for (const u of byConv.values()) for (const k of ['input', 'cacheWrite', 'cacheRead', 'output', 'messages']) t[k] += u[k];
  return { total: t, conversations: byConv.size };
}

function sessionTable(list, compact = false) {
  return h('table', {},
    h('tr', {},
      h('th', {}, tr('Started', 'Início')), h('th', {}, tr('Session', 'Sessão')), h('th', {}, tr('Agent', 'Agente')),
      h('th', {}, tr('Folder', 'Pasta')), h('th', {}, 'Tokens'), h('th', {}, tr('Status', 'Estado')), h('th', {}, ''),
    ),
    list.map((s) =>
      h('tr', { class: [s.mode === 'browser' ? 'click' : '', s.activity?.state === 'needs' ? 'alert' : ''].join(' ').trim() || null, onclick: s.mode === 'browser' ? () => (location.hash = `#/s/${s.id}`) : null },
        h('td', {}, fmtDate(s.createdAt)),
        h('td', {}, s.title, s.error ? h('div', { class: 'note', style: 'color:var(--err)' }, s.error) : null,
          s.activity?.state === 'needs' && s.activity.message ? h('div', { class: 'note', style: 'color:var(--warn)' }, s.activity.message) : null),
        h('td', {}, `${s.agent} / ${s.profile}`, s.model || s.effort ? h('div', { class: 'note' }, [s.model, s.effort].filter(Boolean).join(' · ')) : null),
        h('td', {}, whereLabel(s), h('div', { class: 'note' }, modeLabel(s.mode))),
        h('td', {}, usageCell(s)),
        h('td', {}, statePill(s)),
        h('td', { class: 'actions' }, sessionActions(s, compact)),
      ),
    ),
  );
}

function viewSessions(main) {
  const draw = () =>
    main.replaceChildren(
      h('div', { class: 'page-head' },
        h('div', { class: 'grow' },
          h('h1', {}, tr('Sessions', 'Sessões')),
          h('div', { class: 'sub' }, tr('All sessions launched by the Orchestrator (kept in .state\\sessions).', 'Todas as sessões lançadas pelo Orchestrator (guardadas em .state\\sessions).')),
        ),
      ),
      store.sessions.length ? h('div', { class: 'card' }, sessionTable(store.sessions)) : h('div', { class: 'empty' }, tr('No sessions yet.', 'Ainda não há sessões.')),
    );
  draw();
  onRefresh = draw;
}

async function stopSession(s) {
  try {
    await api('POST', `/api/sessions/${s.id}/stop`, {});
    toast(tr('Session stopped.', 'Sessão terminada.'));
    await refreshLists();
    onRefresh?.();
  } catch (e) {
    toast(e.message, true);
  }
}

async function resumeSession(s, mode) {
  try {
    const rec = await api('POST', `/api/sessions/${s.id}/resume`, { mode });
    closeDialog();
    await refreshLists();
    if (rec.mode === 'browser') location.hash = `#/s/${rec.id}`;
    else {
      toast(tr('Session resumed in an external window.', 'Sessão retomada numa janela externa.'));
      onRefresh?.();
    }
  } catch (e) {
    toast(e.message, true);
  }
}

// ------------------------------------------------------------------ integrar uma cópia isolada

async function integrateDialog(s) {
  let info;
  try {
    info = await api('GET', `/api/sessions/${s.id}/worktree`);
  } catch (e) {
    toast(e.message, true);
    return;
  }
  const after = async (msg) => {
    toast(msg);
    await refreshLists();
    onRefresh?.();
    const fresh = store.sessions.find((x) => x.id === s.id);
    if (fresh && !fresh.worktreeRemoved) integrateDialog(fresh);
    else closeDialog();
  };
  const integrateAgent = async (mode) => {
    try {
      const rec = await api('POST', `/api/sessions/${s.id}/integrate`, { mode });
      closeDialog();
      await refreshLists();
      if (rec.mode === 'browser') location.hash = `#/s/${rec.id}`;
      else toast(tr('Integration agent opened in an external window.', 'Agente de integração aberto numa janela externa.'));
    } catch (e) {
      toast(e.message, true);
    }
  };
  const nothing = !info.commits.length;
  const busyMain = info.mainBusy
    ? tr(`An agent is working in the main repository (${info.mainBusy}): the merge changes files in its folder.`, `Há um agente a trabalhar no repo principal (${info.mainBusy}): o merge muda ficheiros na pasta dele.`)
    : null;
  const n = info.uncommitted.length;
  const mainState = info.mainChanges
    ? tr(`${info.mainChanges} uncommitted change(s)`, `${info.mainChanges} alteração(ões) por commitar`)
    : tr('clean', 'limpo');

  openDialog(
    h('h2', {}, tr(`Integrate ${info.branch} → ${info.baseBranch}`, `Integrar ${info.branch} → ${info.baseBranch}`)),
    h('p', { class: 'note' }, tr(`Copy: ${info.path}`, `Cópia: ${info.path}`)),
    info.merged && !nothing
      ? h('div', { class: 'ok-box' }, tr(`This branch is already integrated into ${info.baseBranch}. The copy can be deleted.`, `Este branch já está integrado no ${info.baseBranch}. Pode apagar a cópia.`))
      : null,
    n
      ? h('div', { class: 'warn-box' },
          tr(
            `The copy has ${n} uncommitted change(s), which are not included in the integration. If they are to be kept, commit them in the copy or resume the agent and ask it to.`,
            `A cópia tem ${n} alteração(ões) por commitar, que não entram na integração. Se forem para ficar, faça o commit na cópia ou retome o agente e peça-lho.`,
          ),
        )
      : null,
    busyMain ? h('div', { class: 'warn-box' }, busyMain) : null,
    h('h3', {}, tr(`Commits to integrate (${info.commits.length})`, `Commits por integrar (${info.commits.length})`)),
    nothing ? h('p', { class: 'note' }, tr('None: there are no commits on this branch yet.', 'Nenhum: ainda não há commits neste branch.')) : h('pre', { class: 'box' }, info.commits.join('\n')),
    info.diffStat ? [h('h3', {}, tr('Changed files', 'Ficheiros alterados')), h('pre', { class: 'box' }, info.diffStat)] : null,
    h('h3', {}, tr('Main repository', 'Repo principal')),
    h('p', { class: 'note' }, `branch ${info.mainBranch} · ${mainState}`),
    h('div', { class: 'dialog-actions', style: 'flex-wrap:wrap' },
      h('button', {
        class: 'primary',
        disabled: nothing || info.merged,
        title: tr('git merge --no-ff in the main repository; on conflicts it is aborted and nothing changes', 'git merge --no-ff no repo principal; se houver conflitos é desfeito e nada muda'),
        onclick: async () => {
          try {
            await api('POST', `/api/sessions/${s.id}/merge`, {});
            await after(tr('Integrated into the main repository.', 'Integrado no repo principal.'));
          } catch (e) {
            toast(e.message, true);
          }
        },
      }, tr('Direct merge', 'Merge directo')),
      h('button', {
        disabled: nothing || info.merged,
        title: tr('Launches an agent in the main repository that performs the merge and resolves conflicts', 'Lança um agente no repo principal que faz o merge e resolve conflitos'),
        onclick: () => integrateAgent('browser'),
      }, tr('Integrate with agent', 'Integrar com agente')),
      h('button', { disabled: nothing || info.merged, onclick: () => integrateAgent('external') }, tr('… with agent outside', '… com agente fora')),
      (info.merged || nothing) && !n
        ? h('button', {
            onclick: async () => {
              try {
                await api('POST', `/api/sessions/${s.id}/worktree/remove`, {});
                await after(tr('Copy and branch deleted.', 'Cópia e branch apagados.'));
              } catch (e) {
                toast(e.message, true);
              }
            },
          }, tr('Delete copy', 'Apagar cópia'))
        : confirmButton(tr('Discard copy', 'Descartar cópia'), tr('Confirm: delete without integrating', 'Confirmar: apagar sem integrar'), async () => {
            try {
              await api('POST', `/api/sessions/${s.id}/worktree/remove`, { force: true });
              await after(tr('Copy and branch deleted (not integrated).', 'Cópia e branch apagados (sem integrar).'));
            } catch (e) {
              toast(e.message, true);
            }
          }),
      h('button', { onclick: closeDialog }, tr('Close', 'Fechar')),
    ),
  );
}

// ------------------------------------------------------------------ terminal

async function viewTerminal(main, id) {
  await refreshLists();
  const s = store.sessions.find((x) => x.id === id);
  if (!s) throw new Error(tr('Session not found.', 'Sessão não encontrada.'));
  main.className = 'terminal-mode';

  const statusEl = h('span', {});
  const actions = h('div', { class: 'row' });
  const back = s.projectId ? `#/p/${enc(s.projectId)}` : '#/sessions';
  const termEl = h('div', { class: 'term-wrap' });
  const msgEl = h('div', { class: 'note', style: 'color:var(--warn)' });
  const usageEl = h('span', {});
  main.replaceChildren(
    h('div', { class: 'term-head' },
      h('a', { href: back }, tr('← Back', '← Voltar')),
      h('div', { class: 'grow' },
        h('div', { class: 'title' }, s.title),
        h('div', { class: 'note' }, [`${s.agent} / ${s.profile}`, s.model, s.effort, whereLabel(s), fmtDate(s.createdAt)].filter(Boolean).join(' · '), usageEl),
        msgEl,
      ),
      statusEl,
      actions,
    ),
    termEl,
    h('div', { class: 'term-foot' },
      tr(
        'Ctrl+C with selected text copies · Ctrl+V pastes · Shift+Enter new line · closing the browser does not stop the agent',
        'Ctrl+C com texto seleccionado copia · Ctrl+V cola · Shift+Enter nova linha · fechar o browser não pára o agente',
      ),
    ),
  );

  let lastKey = '';
  const drawHead = () => {
    const cur = store.sessions.find((x) => x.id === id) ?? s;
    const u = cur.usage;
    usageEl.textContent = u ? tr(` · ${fmtTok(freshTokens(u))} new tokens · context ${fmtTok(u.context)}`, ` · ${fmtTok(freshTokens(u))} tokens novos · contexto ${fmtTok(u.context)}`) : '';
    usageEl.title = u ? usageTitle(u) : '';
    const key = `${LANG}|${cur.status}|${cur.activity?.state}|${cur.activity?.message}|${cur.mergedAt}|${cur.worktreeRemoved}`;
    if (key === lastKey) return;
    lastKey = key;
    statusEl.replaceChildren(statePill(cur));
    msgEl.textContent = cur.activity?.state === 'needs' ? cur.activity.message : '';
    actions.replaceChildren(...sessionActions(cur, true).filter((b) => b.dataset.action !== 'open'));
  };
  drawHead();
  onRefresh = drawHead;

  const term = new Terminal({
    fontFamily: '"Cascadia Mono", "Cascadia Code", Consolas, monospace',
    fontSize: 13,
    cursorBlink: true,
    scrollback: 20000,
    theme: { background: '#000000', foreground: '#e4e4e4', cursor: '#6798ff', selectionBackground: '#2a3f6b' },
  });
  const fit = new FitAddon.FitAddon();
  term.loadAddon(fit);
  term.open(termEl);
  fit.fit();

  const ws = new WebSocket(`ws://${location.host}/ws/sessions/${enc(id)}`);
  const send = (obj) => ws.readyState === WebSocket.OPEN && ws.send(JSON.stringify(obj));
  const sendSize = () => send({ t: 'r', c: term.cols, r: term.rows });
  let ended = s.status !== 'running';

  ws.onopen = () => {
    sendSize();
    if (!ended) term.focus();
  };
  ws.onmessage = (ev) => {
    const msg = JSON.parse(ev.data);
    if (msg.t === 'd') term.write(msg.d);
    else if (msg.t === 'exit') {
      ended = true;
      if (s.mode === 'external') {
        term.write(`\x1b[90m${tr('This session runs in an external window: its output does not pass through the browser.', 'Esta sessão corre numa janela externa: o que lá aparece não passa pelo browser.')}\x1b[0m\r\n`);
      } else {
        const state = stateInfo(msg.status)[1];
        const code = msg.code !== null && msg.code !== undefined ? tr(`, code ${msg.code}`, `, código ${msg.code}`) : '';
        term.write(`\r\n\x1b[90m[${tr('session', 'sessão')} ${state}${code}]\x1b[0m\r\n`);
      }
      refreshLists().then(drawHead);
    }
  };
  ws.onclose = (ev) => {
    if (!ended && ev.code !== 1000) term.write(`\r\n\x1b[33m[${tr('connection to the server lost — reload the page', 'ligação ao servidor perdida — recarregue a página')}]\x1b[0m\r\n`);
  };

  term.onData((d) => !ended && send({ t: 'i', d }));
  term.attachCustomKeyEventHandler((e) => {
    if (e.type !== 'keydown') return true;
    if (e.ctrlKey && !e.shiftKey && e.key.toLowerCase() === 'c' && term.hasSelection()) {
      navigator.clipboard.writeText(term.getSelection()).catch(() => {});
      term.clearSelection();
      return false;
    }
    if (e.ctrlKey && e.key.toLowerCase() === 'v') return false; // deixa o browser colar
    if (e.shiftKey && e.key === 'Enter') {
      if (!ended) send({ t: 'i', d: '\x1b\r' });
      return false;
    }
    return true;
  });

  let raf = 0;
  const ro = new ResizeObserver(() => {
    cancelAnimationFrame(raf);
    raf = requestAnimationFrame(() => {
      try {
        fit.fit();
        sendSize();
      } catch { /* vista já fechada */ }
    });
  });
  ro.observe(termEl);

  cleanup = () => {
    ro.disconnect();
    ws.close(1000);
    term.dispose();
  };
}

// ------------------------------------------------------------------ agentes e perfis

/** Nome do perfil, com "Mudar nome" que o troca por um campo de texto. */
function profileName(agent, profile, redraw) {
  const box = h('div', { class: 'row' });
  const show = () =>
    box.replaceChildren(
      h('strong', {}, profile.label),
      ...(agent.defaultProfile === profile.id ? [h('span', { class: 'pill info' }, tr('default', 'predefinido'))] : []),
      h('button', { class: 'small', title: tr('Rename this profile', 'Mudar o nome deste perfil'), onclick: edit }, tr('Rename', 'Mudar nome')),
    );
  async function save(input) {
    try {
      await api('PUT', `/api/agents/${enc(agent.id)}/profiles/${enc(profile.id)}`, { label: input.value });
      store.meta = await api('GET', '/api/state');
      toast(tr('Profile renamed.', 'Nome do perfil alterado.'));
      redraw();
    } catch (e) {
      toast(e.message, true);
    }
  }
  function edit() {
    const input = h('input', { type: 'text', value: profile.label, style: 'width:180px' });
    input.addEventListener('keydown', (e) => {
      if (e.key === 'Enter') save(input);
      if (e.key === 'Escape') show();
    });
    box.replaceChildren(input, h('button', { class: 'small primary', onclick: () => save(input) }, tr('Save', 'Guardar')), h('button', { class: 'small', onclick: show }, tr('Cancel', 'Cancelar')));
    input.focus();
    input.select();
  }
  show();
  return box;
}

async function viewAgents(main) {
  if (!store.accounts) await loadAccounts();
  const draw = () => {
    const cards = store.meta.agents.map((a) => {
      const idInput = h('input', { type: 'text', placeholder: tr('id (e.g. personal)', 'id (ex.: pessoal)') });
      const labelInput = h('input', { type: 'text', placeholder: tr('Name (e.g. Personal)', 'Nome (ex.: Pessoal)') });
      return h('section', { class: 'card' },
        h('div', { class: 'page-head', style: 'margin-bottom:8px' },
          h('div', { class: 'grow' }, h('h2', { style: 'margin:0' }, a.label), h('div', { class: 'note' }, a.installed ? h('code', {}, a.path) : tr('Not installed on this computer', 'Não instalado neste PC'))),
          h('span', { class: `pill ${a.installed ? 'ok' : 'warn'}` }, a.installed ? tr('installed', 'instalado') : tr('not installed', 'não instalado')),
        ),
        a.notes ? h('p', { class: 'note' }, a.notes) : null,
        a.profiles.length
          ? h('table', {},
              h('tr', {}, h('th', {}, tr('Profile', 'Perfil')), h('th', {}, tr('Account', 'Conta')), h('th', {}, tr('In use', 'Em uso')), h('th', {}, '')),
              a.profiles.map((p) => {
                const using = store.sessions.filter((s) => s.status === 'running' && s.agent === a.id && s.profile === p.id).length;
                return h('tr', {},
                  h('td', {}, profileName(a, p, draw), h('div', { class: 'note' }, p.configDir ? h('code', {}, p.configDir) : tr("the agent's normal login (the same one used in the terminal)", 'login normal do agente (o mesmo que usas no terminal)'))),
                  h('td', {}, accountLine(a.id, p.id) ?? h('span', { class: 'note' }, a.installed ? tr('this agent does not report the account', 'este agente não diz a conta') : '—')),
                  h('td', {}, using ? h('span', { class: 'pill info' }, tr(`${using} session(s)`, `${using} sessão(ões)`)) : h('span', { class: 'note' }, '—')),
                  h('td', { class: 'actions wrap' },
                    a.profiles.length > 1 && a.defaultProfile !== p.id
                      ? h('button', {
                          class: 'small',
                          title: tr('Listed first and preselected when launching an agent', 'Aparece em primeiro na lista e vem já seleccionado ao lançar um agente'),
                          onclick: async () => {
                            try {
                              await api('PUT', `/api/agents/${enc(a.id)}/default-profile`, { profile: p.id });
                              store.meta = await api('GET', '/api/state');
                              toast(tr(`"${p.label}" is now the default profile.`, `"${p.label}" é agora o perfil predefinido.`));
                              draw();
                            } catch (e) {
                              toast(e.message, true);
                            }
                          },
                        }, tr('Make default', 'Tornar predefinido'))
                      : null,
                    h('button', { class: 'small', disabled: !a.installed, onclick: () => loginProfile(a, p, 'browser') }, tr('Login in the browser', 'Login no browser')),
                    h('button', { class: 'small', disabled: !a.installed, onclick: () => loginProfile(a, p, 'external') }, tr('Login outside', 'Login fora')),
                  ),
                );
              }),
            )
          : h('p', { class: 'note' }, tr('No profiles.', 'Sem perfis.')),
        a.canSeparateAccounts
          ? h('div', { class: 'row', style: 'margin-top:12px' },
              h('div', { style: 'width:160px' }, idInput),
              h('div', { style: 'width:200px' }, labelInput),
              h('button', {
                onclick: async () => {
                  try {
                    await api('POST', `/api/agents/${enc(a.id)}/profiles`, { id: idInput.value, label: labelInput.value });
                    store.meta = await api('GET', '/api/state');
                    toast(tr('Profile created. Log in to it before using it.', 'Perfil criado. Faça o login nele para o usar.'));
                    draw();
                  } catch (e) { toast(e.message, true); }
                },
              }, tr('Add profile', 'Adicionar perfil')),
              h('span', { class: 'note' }, tr('Each new profile has its own login folder, separate from the others.', 'Cada perfil novo tem a sua pasta de login, separada das outras.')),
            )
          : h('p', { class: 'note' }, tr('There is no configured way of separating accounts for this agent yet.', 'Ainda não há forma configurada de separar contas deste agente.')),
      );
    });
    main.replaceChildren(
      h('div', { class: 'page-head' },
        h('div', { class: 'grow' },
          h('h1', {}, tr('Agents and profiles', 'Agentes e perfis')),
          h('div', { class: 'sub' }, tr('Each profile is an account. The "Account" column shows which account each profile is currently logged in with.', 'Cada perfil é uma conta. A coluna "Conta" mostra com que conta cada perfil está ligado neste momento.')),
        ),
        h('button', {
          onclick: async (e) => {
            e.target.disabled = true;
            await loadAccounts(true);
            draw();
          },
        }, tr('Refresh accounts', 'Actualizar contas')),
      ),
      h('div', { class: 'stack' }, cards),
    );
  };
  draw();
}

async function loginProfile(agent, profile, mode) {
  try {
    const rec = await api('POST', `/api/agents/${enc(agent.id)}/profiles/${enc(profile.id)}/login`, { mode });
    store.accounts = null; // a conta pode mudar com o login
    await refreshLists();
    if (rec.mode === 'browser') location.hash = `#/s/${rec.id}`;
    else toast(tr('Login terminal opened in an external window. After logging in, press "Refresh accounts".', 'Terminal de login aberto numa janela externa. Depois do login, carregue em "Actualizar contas".'));
  } catch (e) {
    toast(e.message, true);
  }
}

// ------------------------------------------------------------------ adicionar projecto

async function addProjectDialog() {
  try {
    const candidates = await api('GET', '/api/candidates');
    const devRoot = store.meta.settings.devRoot;
    openDialog(
      h('h2', {}, tr('Add project', 'Adicionar projecto')),
      h('p', { class: 'note' },
        tr(
          `Folders of ${devRoot} that are not registered yet. Registering creates only projects\\<name>\\project.json in the Orchestrator; the repository is not changed.`,
          `Pastas de ${devRoot} que ainda não estão registadas. O registo cria só projects\\<nome>\\project.json no Orchestrator; o repo não é alterado.`,
        ),
      ),
      candidates.length
        ? h('div', { class: 'candidate-list' },
            candidates.map((c) =>
              h('button', {
                onclick: async () => {
                  try {
                    const p = await api('POST', '/api/projects', { folder: c });
                    closeDialog();
                    await refreshLists();
                    location.hash = `#/p/${enc(p.id)}`;
                  } catch (e) { toast(e.message, true); }
                },
              }, c),
            ),
          )
        : h('div', { class: 'empty' }, tr('All folders are already registered.', 'Todas as pastas já estão registadas.')),
      h('div', { class: 'dialog-actions' }, h('button', { onclick: closeDialog }, tr('Close', 'Fechar'))),
    );
  } catch (e) {
    toast(e.message, true);
  }
}

// ------------------------------------------------------------------ arranque

async function boot() {
  $('#add-project').addEventListener('click', addProjectDialog);
  window.addEventListener('hashchange', render);
  try {
    store.meta = await api('GET', '/api/state');
    LANG = store.meta.settings.language || 'en';
    applyStaticTexts();
    await refreshLists();
  } catch (e) {
    applyStaticTexts();
    $('#main').replaceChildren(h('div', { class: 'err-box' }, tr(`Could not reach the server: ${e.message}`, `Não consegui falar com o servidor: ${e.message}`)));
    return;
  }
  render();
  // As contas demoram um pouco (perguntam a cada CLI): carregam em segundo plano.
  loadAccounts().then(() => {
    if (location.hash.startsWith('#/agents')) render();
    else accountWatchers.forEach((f) => f());
  });
  // Estados e listas actualizados a cada 2 s; a vista actual decide o que redesenha (o formulário nunca).
  setInterval(async () => {
    try {
      await refreshLists();
      onRefresh?.();
    } catch { /* servidor parado */ }
  }, 2000);
}

boot();
