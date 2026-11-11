'use strict';
/* Orchestrator — interface (JavaScript simples, sem passo de compilação). */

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
  return new Date(iso).toLocaleString('pt-PT', { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit' });
}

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

const STATE = {
  working: ['info', 'a trabalhar'],
  needs: ['needs', 'precisa de ti'],
  idle: ['idle', 'à espera de ti'],
  starting: ['info', 'a arrancar'],
  running: ['info', 'a correr'],
  ended: ['', 'terminada'],
  interrupted: ['warn', 'interrompida'],
  failed: ['err failed', 'falhou'],
};

/** Estado a mostrar: nas sessões a correr vem dos hooks do agente (quando os há). */
function stateOf(s) {
  if (s.status !== 'running') return s.status;
  if (s.activity) return s.activity.state;
  return s.hooks ? 'starting' : 'running';
}

function statePill(s) {
  const k = stateOf(s);
  const [cls, label] = STATE[k] ?? ['', k];
  const tip = s.activity?.message || (k === 'idle' ? 'Acabou a sua vez e está à espera de nova instrução.' : null);
  return h('span', { class: `pill ${cls}`, title: tip }, k === 'working' ? h('span', { class: 'spin' }) : null, label);
}

const waitingForMe = (s) => s.status === 'running' && (s.activity?.state === 'needs' || s.activity?.state === 'idle');

const TASK_PILL = { pronta: 'ok', 'por-detalhar': 'warn', bloqueada: 'err' };
const taskPill = (s) => h('span', { class: `pill ${TASK_PILL[s] ?? ''}` }, s);
const modeLabel = (m) => (m === 'external' ? 'janela externa' : 'browser');

function accountLine(agentId, profileId) {
  const a = store.accounts?.[`${agentId}/${profileId}`];
  if (!a) return null;
  if (a.error) return h('span', { class: 'note' }, 'não consegui ver a conta');
  if (a.loggedIn === false) return h('span', { style: 'color:var(--warn)' }, 'sem login');
  return h('span', { title: [a.orgName, a.plan].filter(Boolean).join(' · ') }, a.email || a.orgName || 'com login');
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
  return h('button', { class: 'small link-btn', onclick: () => setShowArchived(!showArchived) }, showArchived ? 'Esconder arquivados' : `Mostrar arquivados (${n})`);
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
        h('a', { href: `#/p/${enc(p.id)}`, class: [route.startsWith(`#/p/${enc(p.id)}`) ? 'active' : '', p.archived ? 'archived' : ''].join(' ').trim() || null, title: p.archived ? 'Arquivado' : null },
          dotCls ? h('span', { class: `dot ${dotCls}`, title: `${mine.length} agente(s)` }) : null,
          p.name,
          h('span', { class: 'meta' }, mine.length > 1 ? `${mine.length} ag.` : p.taskCount ? String(p.taskCount) : ''),
        ),
      );
    }),
  );
  if (!store.projects.length) list.append(h('li', { class: 'note', style: 'padding:6px 8px' }, 'Nenhum projecto registado.'));
  if (toggle) list.append(h('li', { style: 'padding:4px 8px' }, toggle));

  const running = store.sessions.filter((s) => s.status === 'running' && s.kind !== 'login');
  const waiting = running.filter(waitingForMe).length;
  const badge = $('#running-count');
  badge.hidden = !running.length;
  badge.textContent = waiting ? `${waiting}/${running.length}` : String(running.length);
  badge.className = `count ${waiting ? 'warn' : ''}`;
  badge.title = waiting ? `${waiting} à tua espera de ${running.length} a correr` : `${running.length} a correr`;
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
    else if (parts[0] === 'sessoes') viewSessions(main);
    else if (parts[0] === 'agentes') await viewAgents(main);
    else viewHome(main);
  } catch (e) {
    main.replaceChildren(h('div', { class: 'err-box' }, e.message));
  }
}

// ------------------------------------------------------------------ início

function viewHome(main) {
  const draw = () => {
    const running = store.sessions.filter((s) => s.status === 'running' && s.kind !== 'login');
    main.replaceChildren(
      h('div', { class: 'page-head' },
        h('div', { class: 'grow' }, h('h1', {}, 'Início'), h('div', { class: 'sub' }, `Projectos em ${store.meta.settings.devRoot}`)),
      ),
      h('div', { class: 'stack' },
        usageTodayCard(),
        h('section', { class: 'card' },
          h('h2', {}, 'Agentes a correr'),
          running.length ? sessionTable(running, true) : h('div', { class: 'note' }, 'Nenhum agente a correr. Abra um projecto para lançar um.'),
        ),
        h('section', { class: 'card' },
          h('div', { class: 'row', style: 'justify-content:space-between;margin-bottom:10px' }, h('h2', { style: 'margin:0' }, 'Projectos'), archivedToggle()),
          store.projects.length
            ? h('table', {},
                h('tr', {}, h('th', {}, 'Projecto'), h('th', {}, 'Tasks'), h('th', {}, 'Agentes'), h('th', {}, 'Repo')),
                visibleProjects().map((p) =>
                  h('tr', { class: `click${p.archived ? ' archived' : ''}`, onclick: () => (location.hash = `#/p/${enc(p.id)}`) },
                    h('td', {}, p.name, p.archived ? h('span', { class: 'pill', style: 'margin-left:8px' }, 'arquivado') : null),
                    h('td', {}, String(p.taskCount)),
                    h('td', {}, p.running.length ? String(p.running.length) : ''),
                    h('td', {}, h('code', {}, p.repoPath)),
                  ),
                ),
              )
            : h('div', { class: 'empty' }, 'Ainda não há projectos. Use o + na barra lateral para adicionar uma pasta de ', store.meta.settings.devRoot, '.'),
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
    h('h2', {}, 'Uso hoje'),
    h('table', {}, h('tr', {}, h('th', {}, 'Perfil'), h('th', {}, 'Tokens novos'), h('th', {}, 'Lidos da cache'), h('th', {}, 'Conversas')), rows),
    h('p', { class: 'note' }, 'Só das sessões lançadas pela app (Claude Code). "Novos" = entrada sem cache + escrita na cache + saída, o que mais pesa no plano; os lidos da cache contam muito menos.'),
  );
}

// ------------------------------------------------------------------ projecto

function projectAgentsCard(projectId) {
  const card = h('section', { class: 'card' });
  const draw = () => {
    const list = store.sessions.filter((s) => s.projectId === projectId && s.status === 'running');
    card.replaceChildren(
      h('h2', {}, `Agentes neste projecto (${list.length})`),
      list.length
        ? h('div', { class: 'mini-list' },
            list.map((s) =>
              h('div', { class: 'mini' },
                h('div', { class: 'grow' },
                  h('div', {}, s.title.replace(/^[^·]+· /, '')),
                  h('div', { class: 'note' }, [s.isolation === 'worktree' ? `cópia ${s.worktree?.branch}` : 'repo principal', modeLabel(s.mode)].join(' · ')),
                ),
                statePill(s),
                s.mode === 'browser' ? h('button', { class: 'small', onclick: () => (location.hash = `#/s/${s.id}`) }, 'Abrir') : null,
              ),
            ),
          )
        : h('div', { class: 'note' }, 'Nenhum agente a trabalhar neste projecto.'),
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
    card.replaceChildren(
      h('table', {},
        h('tr', {}, h('th', {}, 'ID'), h('th', {}, 'Task'), h('th', {}, 'Estado'), h('th', {}, 'Prioridade'), h('th', {}, '')),
        shown.map((t) =>
          h('tr', { class: 'click', onclick: () => (location.hash = `#/p/${enc(p.id)}/t/${enc(t.file)}`) },
            h('td', {}, t.id), h('td', {}, t.title), h('td', {}, taskPill(t.status)), h('td', {}, t.priority),
            h('td', { class: 'actions' }, h('span', { class: 'note' }, t.status === 'por-detalhar' ? 'abrir para detalhar →' : 'abrir para lançar →')),
          ),
        ),
      ),
      pages > 1
        ? h('div', { class: 'pager' },
            h('button', { class: 'small', disabled: page === 1, onclick: () => go(page - 1) }, '‹ Anterior'),
            h('span', { class: 'note' }, `Página ${page} de ${pages} · ${first + 1}–${first + shown.length} de ${p.tasks.length}`),
            h('button', { class: 'small', disabled: page === pages, onclick: () => go(page + 1) }, 'Seguinte ›'),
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
    ['contexto', 'Contexto'],
    ['roadmap', 'Roadmap'],
    ['sessoes', 'Sessões'],
  ];
  let body;
  if (tab === 'contexto') body = p.context ? h('div', { class: 'md card', html: md(p.context) }) : h('div', { class: 'empty' }, 'Este repo ainda não tem CONTEXT.md.');
  else if (tab === 'roadmap') body = p.roadmap ? h('div', { class: 'md card', html: md(p.roadmap) }) : h('div', { class: 'empty' }, 'Este repo ainda não tem ROADMAP.md.');
  else if (tab === 'sessoes') {
    const list = store.sessions.filter((s) => s.projectId === id);
    body = list.length ? h('div', { class: 'card' }, sessionTable(list)) : h('div', { class: 'empty' }, 'Ainda não houve sessões neste projecto.');
  } else {
    body = p.tasks.length
      ? taskTable(p)
      : h('div', { class: 'empty' }, 'Sem tasks pendentes em ', h('code', {}, `${p.docsDir ? `${p.docsDir.replace(/\//g, '\\')}\\` : ''}tasks\\`), '. Use "Novo agente" à direita para uma sessão sem task.');
  }

  const gitLine = p.git.isRepo
    ? `branch ${p.git.branch}${p.git.changes ? ` · ${p.git.changes} alteração(ões) por commitar` : ' · sem alterações por commitar'}`
    : 'não é um repositório git';
  const agents = projectAgentsCard(id);
  onRefresh = agents.draw;

  main.replaceChildren(
    h('div', { class: 'page-head' },
      h('div', { class: 'grow' },
        h('h1', {}, p.name, p.archived ? h('span', { class: 'pill', style: 'margin-left:10px;vertical-align:middle' }, 'arquivado') : null),
        h('div', { class: 'sub' }, h('code', {}, p.repoPath), ' · ', gitLine),
      ),
      h('button', {
        title: p.archived ? 'Volta a aparecer na barra lateral e no Início' : 'Sai da barra lateral e do Início; continua registado e pode ser reposto',
        onclick: async () => {
          try {
            await api('PUT', `/api/projects/${enc(id)}`, { archived: !p.archived });
            await refreshLists();
            toast(p.archived ? 'Projecto reposto.' : 'Projecto arquivado. Está em "Mostrar arquivados".');
            render();
          } catch (e) {
            toast(e.message, true);
          }
        },
      }, p.archived ? 'Desarquivar' : 'Arquivar'),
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

  const agentSel = h('select', {}, agents.map((a) => h('option', { value: a.id, selected: a.id === agentId }, a.label + (a.installed ? '' : ' (não instalado)'))));
  const profileSel = h('select', {});
  const modelSel = h('select', {});
  const effortSel = h('select', {});
  const defaultsNote = h('div', { class: 'note', style: 'margin:-6px 0 12px' });
  const status = h('div');
  let modelsInfo = null; // o que /api/models devolveu para o agente e perfil escolhidos
  let wantModel = '';
  let wantEffort = '';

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
      h('option', { value: '', title: def ? `vem de: ${def.from}` : '' }, def ? `Por omissão (${def.value})` : 'Por omissão'),
      ...efforts.map((e) => h('option', { value: e, selected: e === keep }, e)),
    );
    effortSel.disabled = !efforts.length;
    const dm = modelsInfo?.defaultModel;
    const parts = [];
    if (!modelSel.value) parts.push(dm ? `modelo ${dm.label} (${dm.from})` : modelsInfo?.source === 'catalog' ? 'modelo: o que o Claude Code escolher para esta conta' : null);
    if (!effortSel.value && def) parts.push(`effort ${def.value} (${def.from})`);
    defaultsNote.textContent = parts.filter(Boolean).length ? `Por omissão: ${parts.filter(Boolean).join(' · ')}` : '';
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
        h('option', { value: '' }, dm ? `Por omissão (${dm.label})` : 'Por omissão'),
        ...main.map(opt),
        ...extra,
        older.length ? h('optgroup', { label: 'Modelos anteriores' }, older.map(opt)) : '',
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
    if (!a.installed) msgs.push(h('div', { class: 'warn-box' }, `O ${a.label} não está instalado neste PC.`));
    if (!a.profiles.length) msgs.push(h('div', { class: 'warn-box' }, 'Este agente não tem perfis. Crie um em Agentes e perfis.'));
    status.replaceChildren(...msgs);
    updateButtons();
  }

  // Instruções: por agora só o core; as categorias aparecem quando existirem em global\stacks e global\topics.
  const cats = store.meta.categories;
  const wantCats = new Set(saved?.categories ?? project.defaultCategories);
  const catBoxes = cats.map((c) => h('input', { type: 'checkbox', value: c, checked: wantCats.has(c) }));
  const catBlock = cats.length
    ? h('div', { class: 'field' }, h('span', { class: 'note' }, 'Instruções (o core vai sempre)'), h('div', { class: 'checks' }, cats.map((c, i) => h('label', {}, catBoxes[i], c))))
    : null;

  const radio = (name, value, checked, disabled, label, hint) =>
    h('label', { class: disabled ? 'disabled' : null },
      h('input', { type: 'radio', name, value, checked, disabled }),
      h('span', {}, label, hint ? h('small', {}, ' ', hint) : null),
    );

  const uid = `${project.id}-${task ? task.file : 'livre'}`;
  const mode = saved?.mode ?? store.meta.settings.defaultMode;
  const modeRadios = h('div', { class: 'radios' },
    radio(`mode-${uid}`, 'browser', mode === 'browser', false, 'Terminal no browser'),
    radio(`mode-${uid}`, 'external', mode === 'external', false, 'Janela externa', '(consola do Windows)'),
  );

  const canWorktree = project.git?.isRepo;
  const iso = 'repo';
  const branchName = project.git?.branch;
  const isoRadios = h('div', { class: 'radios' },
    radio(`iso-${uid}`, 'repo', true, false, 'Repo principal', branchName ? `(branch ${branchName}${mainBusy ? `, partilhado com: ${mainBusy.title.replace(/^[^·]+· /, '')}` : ''})` : mainBusy ? `(partilhado com: ${mainBusy.title.replace(/^[^·]+· /, '')})` : null),
    radio(`iso-${uid}`, 'worktree', iso === 'worktree', !canWorktree, 'Cópia isolada', canWorktree ? `(opcional: pasta e branch próprios orch/…, a partir do ${branchName || 'branch actual'}; integra-se no fim)` : '(o projecto não usa git)'),
  );

  // Sem task: sessão livre ou organizar o projecto (este é sempre no repo principal).
  // Sem CONTEXT.md o repo ainda não foi organizado: é isso que vem escolhido.
  const suggestOrganize = !task && !project.context;
  const kindRadios = task
    ? null
    : h('div', { class: 'radios' },
        radio(`kind-${uid}`, 'free', !suggestOrganize, false, 'Sessão livre', '(fica à espera das tuas instruções)'),
        radio(`kind-${uid}`, 'organize', suggestOrganize, false, 'Organizar o projecto', '(propõe CONTEXT.md, tasks e limpeza; só mexe depois de aprovares)'),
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

  const startLabel = () => ({ task: 'Iniciar task', detail: 'Detalhar', organize: 'Organizar', free: 'Iniciar sessão' })[currentKind()];
  const startBtn = h('button', { type: 'button', class: 'primary', onclick: () => start(collect()) }, startLabel());
  const previewBtn = h('button', { type: 'button', onclick: () => preview(collect()) }, 'Pré-visualizar');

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
        toast('Agente aberto numa janela externa.');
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
    h('h2', {}, detail ? 'Detalhar esta task' : task ? 'Lançar agente nesta task' : 'Novo agente (sem task)'),
    detail
      ? h('p', { class: 'note', style: 'margin-top:-4px' }, 'Esta task está "por-detalhar". Um agente explora o código e preenche o template (sem alterar código). Quando aprovares, passa a "pronta" e já pode ser executada.')
      : null,
    suggestOrganize ? h('div', { class: 'warn-box', style: 'margin-bottom:12px' }, 'Este repo ainda não tem CONTEXT.md. O primeiro passo é "Organizar o projecto": o agente propõe o CONTEXT.md, o ROADMAP.md e as tasks no formato do Orchestrator, e só mexe depois de aprovares.') : null,
    kindRadios ? h('div', { class: 'field' }, h('span', { class: 'note' }, 'O que faz'), kindRadios) : null,
    task && task.status === 'bloqueada' ? h('div', { class: 'warn-box', style: 'margin-bottom:12px' }, 'Atenção: esta task está marcada como bloqueada.') : null,
    mainBusy ? h('p', { class: 'note' }, `Já há um agente no repo principal (${mainBusy.title.replace(/^[^·]+· /, '')}). Este fica na mesma pasta e branch: os dois vêem as alterações um do outro. O novo agente é avisado disso.`) : null,
    status,
    h('label', { class: 'field' }, h('span', {}, 'Agente'), agentSel),
    h('label', { class: 'field' }, h('span', {}, 'Perfil (conta)'), profileSel),
    h('div', { class: 'row-2' },
      h('label', { class: 'field' }, h('span', {}, 'Modelo'), modelSel),
      h('label', { class: 'field' }, h('span', {}, 'Effort'), effortSel),
    ),
    defaultsNote,
    catBlock,
    h('div', { class: 'field' }, h('span', { class: 'note' }, 'Pasta'), isoRadios),
    h('div', { class: 'field' }, h('span', { class: 'note' }, 'Onde abrir'), modeRadios),
    h('div', { class: 'row', style: 'margin-top:14px' }, startBtn, previewBtn),
  );
}

async function preview(input) {
  try {
    const r = await api('POST', '/api/preview', input);
    const env = Object.entries(r.env).map(([k, v]) => `${k}=${v}`).join('\n');
    openDialog(
      h('h2', {}, 'Pré-visualização'),
      h('p', { class: 'note' }, 'Isto é o que vai ser lançado. Nada foi criado ainda.'),
      h('h3', {}, 'Onde'),
      h('pre', { class: 'box' },
        `${modeLabel(r.mode)}\npasta: ${r.cwd}` + (r.worktree ? `\ncópia isolada no branch ${r.worktree.branch} (criada ao iniciar, a partir do branch actual)` : ''),
      ),
      h('h3', {}, 'Comando'),
      h('pre', { class: 'box' }, r.command),
      env ? [h('h3', {}, 'Variáveis de ambiente do perfil'), h('pre', { class: 'box' }, env)] : null,
      h('h3', {}, 'Primeira mensagem'),
      h('pre', { class: 'box' }, r.firstMessage),
      h('h3', {}, `Instruções (${r.systemPromptParts.join(' + ') || 'nenhuma'})`),
      h('p', { class: 'note' }, r.instructionsInFile ? 'Vão num ficheiro que a primeira mensagem manda ler.' : 'Vão como system prompt (--append-system-prompt).'),
      h('pre', { class: 'box' }, r.systemPrompt || '(vazio)'),
      h('div', { class: 'dialog-actions' }, h('button', { onclick: closeDialog }, 'Fechar')),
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
    if (s.mode === 'browser') btns.push(h('button', { class: 'small', onclick: (e) => { stop(e); location.hash = `#/s/${s.id}`; } }, 'Abrir'));
    btns.push(h('button', { class: 'small danger', onclick: (e) => { stop(e); stopSession(s); } }, 'Terminar'));
  } else {
    if (s.mode === 'browser' && !compact) btns.push(h('button', { class: 'small', onclick: (e) => { stop(e); location.hash = `#/s/${s.id}`; } }, 'Ver log'));
    if (s.kind !== 'login' && agent?.installed && !s.worktreeRemoved) {
      btns.push(h('button', { class: 'small', onclick: (e) => { stop(e); resumeSession(s, 'browser'); } }, 'Retomar'));
      if (!compact) btns.push(h('button', { class: 'small', onclick: (e) => { stop(e); resumeSession(s, 'external'); } }, 'Retomar fora'));
    }
  }
  if (s.worktree && !s.worktreeRemoved && s.status !== 'running') {
    btns.push(h('button', { class: 'small primary', onclick: (e) => { stop(e); integrateDialog(s); } }, s.mergedAt ? 'Cópia…' : 'Integrar…'));
  }
  return btns;
}

function whereLabel(s) {
  if (s.kind === 'login') return 'login';
  if (!s.worktree) return s.branch ? `repo principal · ${s.branch}` : 'repo principal';
  if (s.worktreeRemoved) return `cópia ${s.worktree.branch} (apagada${s.mergedAt ? ', integrada' : ''})`;
  return `cópia ${s.worktree.branch}${s.mergedAt ? ' (integrada)' : ''}`;
}

// ------------------------------------------------------------------ tokens

function fmtTok(n) {
  if (n < 1000) return String(n);
  if (n < 1e6) return `${(n / 1e3).toFixed(n < 1e4 ? 1 : 0).replace('.', ',')} k`;
  return `${(n / 1e6).toFixed(1).replace('.', ',')} M`;
}

/** "Novos" = entrada que não veio da cache + escrita na cache + saída: é o que mais pesa no plano. */
const freshTokens = (u) => u.input + u.cacheWrite + u.output;

function usageTitle(u) {
  return [
    `Entrada nova: ${u.input.toLocaleString('pt-PT')}`,
    `Escrita na cache: ${u.cacheWrite.toLocaleString('pt-PT')}`,
    `Lida da cache (mais barata): ${u.cacheRead.toLocaleString('pt-PT')}`,
    `Saída: ${u.output.toLocaleString('pt-PT')}`,
    `Respostas do modelo: ${u.messages}`,
    `Contexto actual: ${u.context.toLocaleString('pt-PT')}`,
    u.model ? `Modelo: ${u.model}` : null,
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
    h('tr', {}, h('th', {}, 'Início'), h('th', {}, 'Sessão'), h('th', {}, 'Agente'), h('th', {}, 'Pasta'), h('th', {}, 'Tokens'), h('th', {}, 'Estado'), h('th', {}, '')),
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
      h('div', { class: 'page-head' }, h('div', { class: 'grow' }, h('h1', {}, 'Sessões'), h('div', { class: 'sub' }, 'Todas as sessões lançadas pelo Orchestrator (guardadas em .state\\sessions).'))),
      store.sessions.length ? h('div', { class: 'card' }, sessionTable(store.sessions)) : h('div', { class: 'empty' }, 'Ainda não há sessões.'),
    );
  draw();
  onRefresh = draw;
}

async function stopSession(s) {
  try {
    await api('POST', `/api/sessions/${s.id}/stop`, {});
    toast('Sessão terminada.');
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
      toast('Sessão retomada numa janela externa.');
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
      else toast('Agente de integração aberto numa janela externa.');
    } catch (e) {
      toast(e.message, true);
    }
  };
  const nothing = !info.commits.length;
  const busyMain = info.mainBusy ? `Há um agente a trabalhar no repo principal (${info.mainBusy}): o merge muda ficheiros na pasta dele.` : null;

  openDialog(
    h('h2', {}, `Integrar ${info.branch} → ${info.baseBranch}`),
    h('p', { class: 'note' }, `Cópia: ${info.path}`),
    info.merged && !nothing ? h('div', { class: 'ok-box' }, 'Este branch já está integrado no ', info.baseBranch, '. Pode apagar a cópia.') : null,
    info.uncommitted.length
      ? h('div', { class: 'warn-box' }, `A cópia tem ${info.uncommitted.length} alteração(ões) por commitar, que não entram na integração. Se forem para ficar, faça o commit na cópia ou retome o agente e peça-lho.`)
      : null,
    busyMain ? h('div', { class: 'warn-box' }, busyMain) : null,
    h('h3', {}, `Commits por integrar (${info.commits.length})`),
    nothing ? h('p', { class: 'note' }, 'Nenhum: ainda não há commits neste branch.') : h('pre', { class: 'box' }, info.commits.join('\n')),
    info.diffStat ? [h('h3', {}, 'Ficheiros alterados'), h('pre', { class: 'box' }, info.diffStat)] : null,
    h('h3', {}, 'Repo principal'),
    h('p', { class: 'note' }, `branch ${info.mainBranch}${info.mainChanges ? ` · ${info.mainChanges} alteração(ões) por commitar` : ' · limpo'}`),
    h('div', { class: 'dialog-actions', style: 'flex-wrap:wrap' },
      h('button', {
        class: 'primary',
        disabled: nothing || info.merged,
        title: 'git merge --no-ff no repo principal; se houver conflitos é desfeito e nada muda',
        onclick: async () => {
          try {
            await api('POST', `/api/sessions/${s.id}/merge`, {});
            await after('Integrado no repo principal.');
          } catch (e) {
            toast(e.message, true);
          }
        },
      }, 'Merge directo'),
      h('button', { disabled: nothing || info.merged, title: 'Lança um agente no repo principal que faz o merge e resolve conflitos', onclick: () => integrateAgent('browser') }, 'Integrar com agente'),
      h('button', { disabled: nothing || info.merged, onclick: () => integrateAgent('external') }, '… com agente fora'),
      (info.merged || nothing) && !info.uncommitted.length
        ? h('button', {
            onclick: async () => {
              try {
                await api('POST', `/api/sessions/${s.id}/worktree/remove`, {});
                await after('Cópia e branch apagados.');
              } catch (e) {
                toast(e.message, true);
              }
            },
          }, 'Apagar cópia')
        : confirmButton('Descartar cópia', 'Confirmar: apagar sem integrar', async () => {
            try {
              await api('POST', `/api/sessions/${s.id}/worktree/remove`, { force: true });
              await after('Cópia e branch apagados (sem integrar).');
            } catch (e) {
              toast(e.message, true);
            }
          }),
      h('button', { onclick: closeDialog }, 'Fechar'),
    ),
  );
}

// ------------------------------------------------------------------ terminal

async function viewTerminal(main, id) {
  await refreshLists();
  const s = store.sessions.find((x) => x.id === id);
  if (!s) throw new Error('Sessão não encontrada.');
  main.className = 'terminal-mode';

  const statusEl = h('span', {});
  const actions = h('div', { class: 'row' });
  const back = s.projectId ? `#/p/${enc(s.projectId)}` : '#/sessoes';
  const termEl = h('div', { class: 'term-wrap' });
  const msgEl = h('div', { class: 'note', style: 'color:var(--warn)' });
  const usageEl = h('span', {});
  main.replaceChildren(
    h('div', { class: 'term-head' },
      h('a', { href: back }, '← Voltar'),
      h('div', { class: 'grow' },
        h('div', { class: 'title' }, s.title),
        h('div', { class: 'note' }, [`${s.agent} / ${s.profile}`, s.model, s.effort, whereLabel(s), fmtDate(s.createdAt)].filter(Boolean).join(' · '), usageEl),
        msgEl,
      ),
      statusEl,
      actions,
    ),
    termEl,
    h('div', { class: 'term-foot' }, 'Ctrl+C com texto seleccionado copia · Ctrl+V cola · Shift+Enter nova linha · fechar o browser não pára o agente'),
  );

  let lastKey = '';
  const drawHead = () => {
    const cur = store.sessions.find((x) => x.id === id) ?? s;
    const u = cur.usage;
    usageEl.textContent = u ? ` · ${fmtTok(freshTokens(u))} tokens novos · contexto ${fmtTok(u.context)}` : '';
    usageEl.title = u ? usageTitle(u) : '';
    const key = `${cur.status}|${cur.activity?.state}|${cur.activity?.message}|${cur.mergedAt}|${cur.worktreeRemoved}`;
    if (key === lastKey) return;
    lastKey = key;
    statusEl.replaceChildren(statePill(cur));
    msgEl.textContent = cur.activity?.state === 'needs' ? cur.activity.message : '';
    actions.replaceChildren(...sessionActions(cur, true).filter((b) => b.textContent !== 'Abrir'));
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
      if (s.mode === 'external') term.write('\x1b[90mEsta sessão corre numa janela externa: o que lá aparece não passa pelo browser.\x1b[0m\r\n');
      else term.write(`\r\n\x1b[90m[sessão ${STATE[msg.status]?.[1] ?? 'terminada'}${msg.code !== null && msg.code !== undefined ? `, código ${msg.code}` : ''}]\x1b[0m\r\n`);
      refreshLists().then(drawHead);
    }
  };
  ws.onclose = (ev) => {
    if (!ended && ev.code !== 1000) term.write('\r\n\x1b[33m[ligação ao servidor perdida — recarregue a página]\x1b[0m\r\n');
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
      ...(agent.defaultProfile === profile.id ? [h('span', { class: 'pill info' }, 'predefinido')] : []),
      h('button', { class: 'small', title: 'Mudar o nome deste perfil', onclick: edit }, 'Mudar nome'),
    );
  async function save(input) {
    try {
      await api('PUT', `/api/agents/${enc(agent.id)}/profiles/${enc(profile.id)}`, { label: input.value });
      store.meta = await api('GET', '/api/state');
      toast('Nome do perfil alterado.');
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
    box.replaceChildren(input, h('button', { class: 'small primary', onclick: () => save(input) }, 'Guardar'), h('button', { class: 'small', onclick: show }, 'Cancelar'));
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
      const idInput = h('input', { type: 'text', placeholder: 'id (ex.: pessoal)' });
      const labelInput = h('input', { type: 'text', placeholder: 'Nome (ex.: Pessoal)' });
      return h('section', { class: 'card' },
        h('div', { class: 'page-head', style: 'margin-bottom:8px' },
          h('div', { class: 'grow' }, h('h2', { style: 'margin:0' }, a.label), h('div', { class: 'note' }, a.installed ? h('code', {}, a.path) : 'Não instalado neste PC')),
          h('span', { class: `pill ${a.installed ? 'ok' : 'warn'}` }, a.installed ? 'instalado' : 'não instalado'),
        ),
        a.notes ? h('p', { class: 'note' }, a.notes) : null,
        a.profiles.length
          ? h('table', {},
              h('tr', {}, h('th', {}, 'Perfil'), h('th', {}, 'Conta'), h('th', {}, 'Em uso'), h('th', {}, '')),
              a.profiles.map((p) => {
                const using = store.sessions.filter((s) => s.status === 'running' && s.agent === a.id && s.profile === p.id).length;
                return h('tr', {},
                  h('td', {}, profileName(a, p, draw), h('div', { class: 'note' }, p.configDir ? h('code', {}, p.configDir) : 'login normal do agente (o mesmo que usas no terminal)')),
                  h('td', {}, accountLine(a.id, p.id) ?? h('span', { class: 'note' }, a.installed ? 'este agente não diz a conta' : '—')),
                  h('td', {}, using ? h('span', { class: 'pill info' }, `${using} sessão(ões)`) : h('span', { class: 'note' }, '—')),
                  h('td', { class: 'actions wrap' },
                    a.profiles.length > 1 && a.defaultProfile !== p.id
                      ? h('button', {
                          class: 'small',
                          title: 'Aparece em primeiro na lista e vem já seleccionado ao lançar um agente',
                          onclick: async () => {
                            try {
                              await api('PUT', `/api/agents/${enc(a.id)}/default-profile`, { profile: p.id });
                              store.meta = await api('GET', '/api/state');
                              toast(`"${p.label}" é agora o perfil predefinido.`);
                              draw();
                            } catch (e) {
                              toast(e.message, true);
                            }
                          },
                        }, 'Tornar predefinido')
                      : null,
                    h('button', { class: 'small', disabled: !a.installed, onclick: () => loginProfile(a, p, 'browser') }, 'Login no browser'),
                    h('button', { class: 'small', disabled: !a.installed, onclick: () => loginProfile(a, p, 'external') }, 'Login fora'),
                  ),
                );
              }),
            )
          : h('p', { class: 'note' }, 'Sem perfis.'),
        a.canSeparateAccounts
          ? h('div', { class: 'row', style: 'margin-top:12px' },
              h('div', { style: 'width:160px' }, idInput),
              h('div', { style: 'width:200px' }, labelInput),
              h('button', {
                onclick: async () => {
                  try {
                    await api('POST', `/api/agents/${enc(a.id)}/profiles`, { id: idInput.value, label: labelInput.value });
                    store.meta = await api('GET', '/api/state');
                    toast('Perfil criado. Faça o login nele para o usar.');
                    draw();
                  } catch (e) { toast(e.message, true); }
                },
              }, 'Adicionar perfil'),
              h('span', { class: 'note' }, 'Cada perfil novo tem a sua pasta de login, separada das outras.'),
            )
          : h('p', { class: 'note' }, 'Ainda não há forma configurada de separar contas deste agente.'),
      );
    });
    main.replaceChildren(
      h('div', { class: 'page-head' },
        h('div', { class: 'grow' }, h('h1', {}, 'Agentes e perfis'), h('div', { class: 'sub' }, 'Cada perfil é uma conta. A coluna "Conta" mostra com que conta cada perfil está ligado neste momento.')),
        h('button', {
          onclick: async (e) => {
            e.target.disabled = true;
            await loadAccounts(true);
            draw();
          },
        }, 'Actualizar contas'),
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
    else toast('Terminal de login aberto numa janela externa. Depois do login, carregue em "Actualizar contas".');
  } catch (e) {
    toast(e.message, true);
  }
}

// ------------------------------------------------------------------ adicionar projecto

async function addProjectDialog() {
  try {
    const candidates = await api('GET', '/api/candidates');
    openDialog(
      h('h2', {}, 'Adicionar projecto'),
      h('p', { class: 'note' }, `Pastas de ${store.meta.settings.devRoot} que ainda não estão registadas. O registo cria só projects\\<nome>\\project.json no Orchestrator; o repo não é alterado.`),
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
        : h('div', { class: 'empty' }, 'Todas as pastas já estão registadas.'),
      h('div', { class: 'dialog-actions' }, h('button', { onclick: closeDialog }, 'Fechar')),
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
    await refreshLists();
  } catch (e) {
    $('#main').replaceChildren(h('div', { class: 'err-box' }, `Não consegui falar com o servidor: ${e.message}`));
    return;
  }
  render();
  // As contas demoram um pouco (perguntam a cada CLI): carregam em segundo plano.
  loadAccounts().then(() => {
    if (location.hash.startsWith('#/agentes')) render();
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
