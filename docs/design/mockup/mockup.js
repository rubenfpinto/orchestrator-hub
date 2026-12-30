// Maquete navegável com dados inventados. Nada disto é código de produção.
const NARROW = 760;
const COUNTDOWN_SECONDS = 8;
const STATES = { work: 'A trabalhar', needs: 'Precisa de si', done: 'À sua espera', error: 'Falhou', free: 'Disponível', queued: 'Na fila' };
const COLUMNS = { off: 'Fora do quadro', todo: 'Por fazer', doing: 'Em curso', review: 'Em revisão', done: 'Concluída' };
const PROJECTS = { shop: { name: 'Loja', hue: 'var(--shop)' }, site: { name: 'Site', hue: 'var(--site)' } };

const agents = [
  { id: 'gestor-loja', lead: true, project: 'shop', role: 'manager', name: 'Gestor', job: 'Tem um plano para aprovar', state: 'needs', look: 2, hair: 'long', extra: 'glasses', model: 'Sonnet', tokens: 48 },
  { id: 'programador-1', project: 'shop', role: 'developer', name: 'Programador 1', task: '014', job: 'Portes grátis no carrinho', state: 'work', look: 1, hair: 'curly', extra: 'headphones', model: 'Opus', tokens: 212 },
  { id: 'programador-2', project: 'shop', role: 'developer', name: 'Programador 2', task: '016', job: 'Validar moradas', state: 'needs', look: 0, hair: 'beanie', model: 'Opus', tokens: 131,
    ask: { what: 'executar um comando', command: 'npm install zod@4', where: 'cópia isolada orch/016-validar-moradas', why: 'Descarrega um pacote da internet e altera o package.json.' } },
  { id: 'revisor', project: 'shop', role: 'reviewer', name: 'Revisor', task: '012', job: 'Recuperar palavra-passe', state: 'work', look: 5, hair: 'beard', extra: 'glasses', model: 'Sonnet', tokens: 64 },
  { id: 'designer', project: 'shop', role: 'designer', name: 'Designer', task: '015', job: 'Página de produto', state: 'done', look: 3, hair: 'bun', model: 'Opus', tokens: 96 },
  { id: 'testes', project: 'shop', role: 'tests', name: 'Testes', task: '011', job: 'Testes do pagamento', state: 'error', look: 4, hair: 'short', model: 'Haiku', tokens: 22 },
  { id: 'documentacao', project: 'shop', role: 'docs', name: 'Documentação', task: '017', job: 'Guia de instalação', state: 'queued', look: 2, hair: 'short', model: 'Haiku', tokens: 0 },
  { id: 'gestor-site', lead: true, project: 'site', role: 'manager', name: 'Gestor', job: 'Sem pedidos', state: 'free', look: 4, hair: 'beard', model: 'Sonnet', tokens: 5 },
  { id: 'programador-site', project: 'site', role: 'developer', name: 'Programador', task: '003', job: 'Formulário de contacto', state: 'work', look: 3, hair: 'long', extra: 'headphones', model: 'Sonnet', tokens: 58 },
];
const tasks = [
  { id: '018', project: 'shop', title: 'Exportar encomendas para CSV', column: 'off' }, { id: '019', project: 'shop', title: 'Cupões de desconto', column: 'off' },
  { id: '005', project: 'site', title: 'Mapa do site', column: 'off' }, { id: '013', project: 'shop', title: 'Filtros na pesquisa', column: 'todo' },
  { id: '017', project: 'shop', title: 'Guia de instalação', column: 'doing' }, { id: '004', project: 'site', title: 'Página de preços', column: 'todo' },
  { id: '014', project: 'shop', title: 'Portes grátis no carrinho', column: 'doing' }, { id: '016', project: 'shop', title: 'Validar moradas', column: 'doing' },
  { id: '015', project: 'shop', title: 'Página de produto', column: 'doing' }, { id: '003', project: 'site', title: 'Formulário de contacto', column: 'doing' },
  { id: '012', project: 'shop', title: 'Recuperar palavra-passe', column: 'review' }, { id: '011', project: 'shop', title: 'Testes do pagamento', column: 'doing' }, { id: '010', project: 'shop', title: 'Entrada com email', column: 'done' },
];
const limits = [
  { id: 'pc', name: 'PC do escritório', kind: 'PC', max: 5 }, { id: 'shop', name: 'Loja', kind: 'Projecto', max: 4 }, { id: 'site', name: 'Site', kind: 'Projecto', max: 2 },
  { id: 'account', name: 'Conta principal', kind: 'Conta, em todos os PCs', max: 6 },
];
const chats = {
  'gestor-loja': [
    { me: 'Quero cupões de desconto na loja até sexta. Divide como achares melhor.' },
    { text: 'Vi a task 019 e o código do carrinho. O desconto tem de ser calculado no servidor, por isso proponho dois agentes, um a seguir ao outro. Não preciso do arquitecto.' },
    { plan: [['developer', 'Programador', 'Regras e cálculo do cupão, com testes', 'Opus · cópia isolada'], ['reviewer', 'Revisor', 'Rever contra os critérios da task', 'Sonnet · quando o programador acabar']] },
  ],
  'programador-2': [
    { me: 'Executa a task 016.' }, { text: 'Li a task e o formulário de morada. Vou validar no servidor e mostrar os erros junto de cada campo.' },
    { did: 'Leu 6 ficheiros e alterou 2', detail: 'src/checkout/address.ts\nsrc/checkout/AddressForm.tsx' }, { text: 'Para validar o código postal preciso do pacote zod, que o projecto ainda não tem.' },
  ],
  designer: [{ me: 'Executa a task 015.' }, { did: 'Alterou 4 ficheiros e fez 1 commit', detail: 'orch/015-pagina-de-produto\n+182 −40' }, { text: 'A página de produto está pronta em PC e telemóvel. Usei as fotografias grandes, como pede a task. Quer que ponha também os produtos relacionados, ou fica para outra task?' }],
  testes: [{ me: 'Executa a task 011.' }, { did: 'Correu os testes do pagamento', detail: '14 passaram, 3 falharam' }, { text: 'O processo terminou com o código 1: a base de dados de testes não está a correr neste PC.' }],
};
const files = {
  'src/checkout/address.ts': { diff: [[' ', "import { api } from '../api';"], ['+', "import { postalCode } from './rules';"], [' ', ''], [' ', 'export async function saveAddress(address: Address) {'], ['-', '  return api.post("/address", address);'], ['+', '  const errors = validate(address);'], ['+', '  if (errors.length > 0) return { errors };'], ['+', '  return api.post("/address", address);'], [' ', '}']] },
  'src/checkout/AddressForm.tsx': { diff: [[' ', '<Field label="Código postal">'], ['-', '  <input name="postal" />'], ['+', '  <input name="postal" aria-invalid={!!errors.postal} />'], ['+', '  <ErrorText>{errors.postal}</ErrorText>'], [' ', '</Field>']] },
  'src/api.ts': { text: ['export const api = {', '  post: (path: string, body: unknown) =>', "    fetch(path, { method: 'POST', body: JSON.stringify(body) }),", '};'] },
  'README.md': { text: ['# Loja', '', 'Loja online com carrinho, pagamento e área de cliente.'] },
};
const ui = { filter: 'all', column: 'doing', terminal: false, changes: true, file: null, timer: 0 };

const $ = (selector) => document.querySelector(selector);
const esc = (text) => String(text).replace(/[&<>"]/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' })[c]);
const agentOf = (id) => agents.find((a) => a.id === id);
const occupies = (a) => !a.lead && ['work', 'needs', 'done'].includes(a.state);
const used = (limit) => agents.filter((a) => occupies(a) && (limit in PROJECTS ? a.project === limit : true)).length;
const blockedBy = (project) => limits.find((l) => (!(l.id in PROJECTS) || l.id === project) && used(l.id) >= l.max);
const attention = () => agents.filter((a) => a.state === 'needs');
const mini = (a) => `<span class="mini ${a.state}">${headSvg(a)}</span>`;
const projectTag = (id) => `<span class="project" style="--hue:${PROJECTS[id].hue}"><i></i>${PROJECTS[id].name}</span>`;

function startWaiting() {
  for (const a of agents) if (a.state === 'queued' && !blockedBy(a.project)) a.state = 'work';
}

/* ---------- ecrãs ---------- */
const agentRow = (a) => `<a class="row ${a.state}" href="#/chat/${a.id}">${mini(a)}<span class="grow"><strong>${a.name} · ${PROJECTS[a.project].name}</strong><small>${a.ask ? `Quer ${a.ask.what}: ${esc(a.ask.command)}` : esc(a.job)}</small></span><span class="state">${STATES[a.state]}</span></a>`;

function home() {
  const waiting = attention(), others = agents.filter((a) => ['done', 'error', 'work'].includes(a.state));
  return `<header class="head"><h1>Visão geral</h1></header>
    ${waiting.length ? `<section><h2>Precisa de si</h2><div class="list">${waiting.map(agentRow).join('')}</div></section>` : ''}
    <section><h2>Equipas</h2><div class="teams">
      <a class="team" href="#/room"><strong>PC do escritório</strong><br><small>${used('pc')} de ${limits[0].max} agentes · 2 projectos</small><div class="heads">${agents.filter(occupies).map(mini).join('')}</div></a>
      <div class="team"><strong>Portátil</strong><br><small>Desligado há 3 h</small></div></div></section>
    <section><h2>Outros agentes</h2><div class="list">${others.map(agentRow).join('')}</div></section>`;
}

const deskCard = (a) => `<a class="desk ${a.state} ${a.lead ? 'lead' : ''}" href="#/chat/${a.id}">${deskSvg(a)}<strong>${a.name}</strong><small>${a.task ? `${a.task} ` : ''}${esc(a.job)}</small><span class="state">${STATES[a.state]}</span></a>`;
function room() {
  return `<header class="head"><h1>Sala do PC do escritório</h1><small>${used('pc')} de ${limits[0].max} agentes</small></header>` + Object.entries(PROJECTS).map(([id, project]) => {
    const count = (column) => tasks.filter((t) => t.project === id && t.column === column).length;
    return `<section class="room" aria-label="${project.name}"><div class="wall">${windowSvg}<h2><a href="#/project/${id}/board">${project.name}</a><small>${used(id)} de ${limits.find((l) => l.id === id).max} agentes</small></h2>
      <a class="whiteboard" href="#/project/${id}/board" aria-label="Quadro de tasks: ${['todo', 'doing', 'review', 'done'].map((c) => `${count(c)} ${COLUMNS[c]}`).join(', ')}">${['todo', 'doing', 'review', 'done'].map((c) => `<div>${COLUMNS[c]}<span class="notes">${'<i></i>'.repeat(count(c))}</span></div>`).join('')}</a></div>
      <div class="floor">${agents.filter((a) => a.project === id).map(deskCard).join('')}</div></section>`;
  }).join('');
}

function board(project) {
  const shown = tasks.filter((t) => (project ?? ui.filter) === 'all' || t.project === (project ?? ui.filter));
  const card = (t) => {
    const a = agents.find((x) => x.task === t.id && x.project === t.project);
    return `<article class="task" draggable="true" data-task="${t.project}/${t.id}">${project ? '' : projectTag(t.project)}<strong>${t.id} ${t.title}</strong>
      ${a ? `<a class="who ${a.state}" href="#/chat/${a.id}">${mini(a)}<span class="state">${STATES[a.state]}</span></a>` : ''}
      <select data-move="${t.project}/${t.id}" aria-label="Mover ${t.title}">${Object.entries(COLUMNS).map(([id, name]) => `<option value="${id}" ${id === t.column ? 'selected' : ''}>${name}</option>`).join('')}</select></article>`;
  };
  const of = (column) => shown.filter((t) => t.column === column);
  return `${project ? '' : `<div class="tabs">${[['all', 'Todos'], ...Object.entries(PROJECTS).map(([id, p]) => [id, p.name])].map(([id, name]) => `<button data-filter="${id}" aria-pressed="${ui.filter === id}">${name}</button>`).join('')}</div>`}
    <div class="tabs columns-tabs">${Object.entries(COLUMNS).map(([id, name]) => `<button data-column="${id}" aria-pressed="${ui.column === id}">${name} ${of(id).length}</button>`).join('')}</div>
    <div class="board">${Object.entries(COLUMNS).map(([id, name]) => `<section class="column ${id === 'off' ? 'off' : ''} ${ui.column === id ? 'shown' : ''}" data-drop="${id}"><h2>${name}<span>${of(id).length}</span></h2>${of(id).map(card).join('') || '<small>Sem tasks.</small>'}</section>`).join('')}</div>`;
}

function fileView() {
  const changed = Object.keys(files).filter((f) => files[f].diff);
  const current = ui.file ?? changed[0], file = files[current];
  const button = (path, depth, extra = '') => `<button data-file="${path}" aria-pressed="${path === current}" style="--depth:${depth}"><bdi>${path.split('/').pop()}</bdi>${extra}</button>`;
  const tree = ui.changes ? changed.map((f) => button(f, 0, `<span><b class="plus">+${files[f].diff.filter((l) => l[0] === '+').length}</b> <b class="minus">−${files[f].diff.filter((l) => l[0] === '-').length}</b></span>`)).join('')
    : `<p style="--depth:0">src/</p><p style="--depth:1">checkout/</p>${button('src/checkout/address.ts', 2)}${button('src/checkout/AddressForm.tsx', 2)}${button('src/api.ts', 1)}${button('README.md', 0)}`;
  const lines = file.diff && ui.changes ? file.diff : (file.text?.map((t) => [' ', t]) ?? file.diff.filter((l) => l[0] !== '-').map((l) => [' ', l[1]]));
  return `<div class="head"><select aria-label="Pasta" style="max-width:100%"><option>Cópia orch/016-validar-moradas</option><option>Repositório principal</option></select>
      <span class="actions"><button data-changes="1" aria-pressed="${ui.changes}" class="${ui.changes ? 'primary' : ''}">Alterações</button><button data-changes="" aria-pressed="${!ui.changes}" class="${ui.changes ? '' : 'primary'}">Todos</button></span></div>
    <div class="files ${ui.file ? 'open' : ''}"><div class="tree">${tree}</div><div class="viewer"><header><button class="close" data-close-file>Voltar</button>${current}</header>
    <pre>${lines.map(([mark, text]) => `<div class="${mark === '+' ? 'add' : mark === '-' ? 'del' : ''}">${mark} ${esc(text)}</div>`).join('')}</pre></div></div>
    <p class="muted" style="margin-top:12px">Só de leitura. Ficheiros ignorados pelo git, chaves e .env não aparecem.</p>`;
}

function project(id, tab) {
  const tabs = [['board', 'Quadro'], ['files', 'Ficheiros']];
  return `<header class="head"><h1>${PROJECTS[id].name}</h1><button data-go="#/chat/gestor-${id === 'shop' ? 'loja' : 'site'}">Falar com o gestor</button></header>
    <nav class="tabs">${tabs.map(([t, name]) => `<a href="#/project/${id}/${t}" ${t === tab ? 'aria-current="page"' : ''}>${name}</a>`).join('')}</nav>${tab === 'files' ? fileView() : board(id)}`;
}

function limitsPage() {
  const queue = agents.filter((a) => a.state === 'queued');
  const usage = [['Programadores', 401], ['Designer', 96], ['Revisor', 64], ['Gestores', 53], ['Testes', 22]];
  return `<header class="head"><h1>Limites</h1><p>Quantos agentes podem estar abertos ao mesmo tempo. O que passar do limite espera na fila.</p></header>
    <section class="list">${limits.map((l) => `<div class="limit"><span class="grow"><strong>${l.name}</strong><br><small>${l.kind} · ${used(l.id)} abertos</small></span>
      <span class="slots" aria-hidden="true">${Array.from({ length: Math.max(l.max, used(l.id)) }, (_, i) => `<i class="${i >= l.max ? 'over' : i < used(l.id) ? 'on' : ''}"></i>`).join('')}</span>
      <span class="stepper"><button data-limit="${l.id}" data-by="-1" aria-label="Menos um em ${l.name}" ${l.max <= 1 ? 'disabled' : ''}>−</button><output>${l.max}</output><button data-limit="${l.id}" data-by="1" aria-label="Mais um em ${l.name}">+</button></span></div>`).join('')}</section>
    <section><h2>Fila</h2>${queue.length ? `<div class="list">${queue.map((a, i) => `<div class="row queued"><strong>${i + 1}.º</strong>${mini(a)}<span class="grow"><strong>${a.name} · ${PROJECTS[a.project].name}</strong><small>${a.task} ${esc(a.job)}. Espera por um lugar em ${blockedBy(a.project)?.name}.</small></span><button data-cancel="${a.id}">Cancelar</button></div>`).join('')}</div>` : '<p class="muted">Ninguém à espera.</p>'}</section>
    <section><h2>Tokens novos hoje, por papel</h2><div class="usage">${usage.map(([name, n]) => `<span>${name}</span><div style="width:${n / 401 * 100}%"></div><span>${n} mil</span>`).join('')}</div></section>`;
}

function chat(id) {
  const a = agentOf(id);
  const log = chats[id] ??= a.lead ? [] : [{ me: `Executa a task ${a.task}.` }, { text: 'Li a task e o contexto do projecto. Estou a trabalhar nela.' }];
  const message = (m) => m.me ? `<div class="me"><p>${esc(m.me)}</p></div>` : m.did ? `<details><summary>${m.did}</summary><pre>${esc(m.detail)}</pre></details>`
    : m.plan ? `<div class="plan"><h2>Plano para a task 019</h2>${m.plan.map(([role, name, job, how]) => `<div class="step">${mini({ role, state: 'free', look: role === 'developer' ? 0 : 5, hair: role === 'developer' ? 'short' : 'beard' })}<span><strong>${name}</strong><small>${job}</small><small>${how}</small></span></div>`).join('')}<div class="actions">${m.approved ? '<span class="done state">Aprovado</span>' : '<button class="primary" data-plan>Aprovar plano</button><button data-focus>Pedir alterações</button>'}</div></div>`
    : `<p>${esc(m.text)}</p>`;
  const terminal = `> Executa a task ${a.task ?? ''}\n\n● Li a task e o contexto do projecto.\n\n${a.ask ? `  Bash command\n  ${a.ask.command}\n\n  Do you want to proceed?\n  ❯ 1. Yes\n    2. No` : '● …'}`;
  return `<div class="chat"><header class="chat-head"><a class="back" href="#/room" aria-label="Voltar à sala">‹</a>${mini(a)}<span class="grow"><strong>${a.name}</strong><small><span class="${a.state} state">${STATES[a.state]}</span> · ${PROJECTS[a.project].name}${a.task ? ` · ${a.task} ${esc(a.job)}` : ''}</small></span>
      <button data-terminal>${ui.terminal ? 'Conversa' : 'Terminal'}</button></header>
    ${ui.terminal ? `<pre class="term">${esc(terminal)}</pre>` : `<div class="log">${log.map(message).join('') || '<p class="muted">Diga ao gestor o que quer fazer. Ele propõe um plano antes de lançar agentes.</p>'}</div>`}
    <div class="dock">${a.ask && !ui.terminal ? `<div class="approval"><strong>${a.name} quer ${a.ask.what}</strong><pre>${esc(a.ask.command)}</pre><p class="muted">${a.ask.why}<br>Onde: ${a.ask.where}</p><div class="actions"><button class="primary" data-answer="yes">Permitir uma vez</button><button data-answer="no">Recusar</button></div></div>` : ''}
      <form class="composer"><textarea rows="1" aria-label="Mensagem" placeholder="${a.ask ? 'Ou diga o que fazer em vez disso' : `Mensagem para ${a.name}`}" ${a.state === 'queued' ? 'disabled' : ''}></textarea><button class="primary" ${a.state === 'queued' ? 'disabled' : ''}>Enviar</button></form></div></div>`;
}

const ICON = { home: '<path d="M3 9l7-6 7 6v8H3z"/>', room: '<path d="M2 11h16M4 11v6M16 11v6M7 11V6h6v5"/>', board: '<path d="M3 3h4v14H3zM8.500 3h4v9h-4zM14 3h3.500v6H14z"/>', limits: '<path d="M3 15a7.500 7.500 0 1114 0M10 13l3.500-5"/>', settings: '<circle cx="10" cy="10" r="3"/><path d="M10 2v3M10 15v3M2 10h3M15 10h3M4.500 4.500l2 2M13.500 13.500l2 2M15.500 4.500l-2 2M6.500 13.500l-2 2"/>' };
function render() {
  const [, page = 'home', id, tab] = (location.hash || '#/home').split('/');
  const link = (to, icon, text, extra = '', css = '') => `<a href="#/${to}" class="${css} ${`${page}/${id ?? ''}`.startsWith(to) ? 'active' : ''}"><svg viewBox="0 0 20 20">${ICON[icon]}</svg>${text}${extra}</a>`;
  const badge = attention().length ? `<span class="count">${attention().length}</span>` : '';
  const pages = { home, room, limits: limitsPage, board: () => `<header class="head"><h1>Quadro</h1></header>${board()}`, project: () => project(id, tab), chat: () => chat(id) };
  $('#app').innerHTML = `<div class="shell"><nav class="nav" aria-label="Principal">${link('home', 'home', 'Início', badge)}${link('room', 'room', 'Sala')}${link('board', 'board', 'Quadro')}${link('limits', 'limits', 'Limites')}
    <span class="group">Projectos</span>${Object.entries(PROJECTS).map(([p, { name }]) => `<a class="sub ${id === p ? 'active' : ''}" href="#/project/${p}/board">${name}</a>`).join('')}
    <a class="last" href="#" data-settings><svg viewBox="0 0 20 20">${ICON.settings}</svg>Definições</a></nav><main class="main">${(pages[page] ?? home)()}</main></div>`;
  const log = $('.log');
  if (log) log.scrollTop = log.scrollHeight;
}

/* ---------- acções ---------- */
function notify(html, seconds = 4) {
  clearTimeout(ui.timer);
  $('#notice').innerHTML = `<div>${html}</div>`;
  ui.timer = setTimeout(() => { $('#notice').innerHTML = ''; }, seconds * 1000);
}

function launch(task) {
  const review = task.column === 'review';
  const waits = blockedBy(task.project);
  const old = agents.findIndex((a) => a.task === task.id && a.project === task.project);
  if (old >= 0) agents.splice(old, 1);
  agents.push({ id: `novo-${Date.now()}`, project: task.project, role: review ? 'reviewer' : 'developer', name: review ? 'Revisor' : 'Programador', task: task.id, job: task.title, state: waits ? 'queued' : 'work', look: agents.length, hair: ['short', 'curly', 'bun', 'beard'][agents.length % 4], model: 'Opus', tokens: 0 });
  render();
  notify(`<p>${waits ? `Sem lugar em ${waits.name}: ficou na fila.` : 'Agente lançado. Já está na sala.'}</p>`);
}

function move(key, column) {
  const task = tasks.find((t) => `${t.project}/${t.id}` === key);
  const before = task.column;
  if (before === column) return;
  task.column = column;
  render();
  if (column === 'done') return notify('<p>O ficheiro da task foi apagado. A alteração segue no commit do trabalho.</p>');
  if (column !== 'doing' && column !== 'review') return;
  const waits = blockedBy(task.project);
  notify(`<p><strong>${column === 'doing' ? 'Lançar um programador' : 'Lançar um revisor'} para a ${task.id}</strong></p><p class="muted">${column === 'doing' ? 'Opus · conta principal' : 'Sonnet · conta principal'}${waits ? `. Sem lugar em ${waits.name}: vai para a fila` : ''}</p>
    ${column === 'doing' ? '<label><input type="checkbox" checked>Cópia isolada</label>' : ''}<div class="countdown"><i style="animation-duration:${COUNTDOWN_SECONDS}s"></i></div><div class="actions"><button class="primary" data-now>Lançar já</button><button data-undo>Cancelar</button></div>`, COUNTDOWN_SECONDS + 1);
  const timer = setTimeout(() => launch(task), COUNTDOWN_SECONDS * 1000);
  $('[data-now]').onclick = () => { clearTimeout(timer); launch(task); };
  $('[data-undo]').onclick = () => { clearTimeout(timer); task.column = before; $('#notice').innerHTML = ''; render(); };
}

document.addEventListener('click', (event) => {
  const target = event.target.closest('button, [data-settings]');
  if (!target) return;
  const d = target.dataset, a = agentOf(location.hash.split('/')[2]);
  if ('settings' in d) { event.preventDefault(); return notify('<p>As definições ficam como estão hoje.</p>'); }
  if (d.go) location.hash = d.go;
  else if (d.filter) ui.filter = d.filter;
  else if (d.column) ui.column = d.column;
  else if (d.file) ui.file = d.file;
  else if ('closeFile' in d) ui.file = null;
  else if ('changes' in d) { ui.changes = !!d.changes; ui.file = null; }
  else if ('terminal' in d) ui.terminal = !ui.terminal;
  else if ('focus' in d) return $('.composer textarea').focus();
  else if (d.limit) { limits.find((l) => l.id === d.limit).max += Number(d.by); startWaiting(); }
  else if (d.cancel) { const i = agents.findIndex((x) => x.id === d.cancel); tasks.find((t) => t.id === agents[i].task && t.project === agents[i].project).column = 'todo'; agents.splice(i, 1); }
  else if (d.answer) {
    chats[a.id].push(d.answer === 'yes' ? { did: 'Permitiu uma vez', detail: a.ask.command } : { did: 'Recusou', detail: a.ask.command }, { text: d.answer === 'yes' ? 'Pacote instalado. Continuo com a validação.' : 'Certo. Valido o código postal sem pacotes novos.' });
    delete a.ask; a.state = 'work';
  } else if ('plan' in d) {
    chats[a.id].find((m) => m.plan).approved = true;
    a.state = 'free'; a.job = 'A acompanhar a task 019';
    const task = tasks.find((t) => t.id === '019'); task.column = 'doing';
    launch(task);
    chats[a.id].push({ text: 'O programador fica com a task 019. Aviso quando a revisão acabar, e peço-lhe autorização antes de integrar.' });
  } else return;
  render();
});
document.addEventListener('submit', (event) => {
  event.preventDefault();
  const box = event.target.querySelector('textarea'), a = agentOf(location.hash.split('/')[2]);
  if (!box.value.trim()) return;
  chats[a.id].push({ me: box.value.trim() });
  if (a.ask) { delete a.ask; }
  if (!a.lead) a.state = 'work';
  render();
  setTimeout(() => { chats[a.id].push({ text: 'Entendido. (Resposta de exemplo da maquete.)' }); if (location.hash.endsWith(a.id)) render(); }, 1200);
});
document.addEventListener('keydown', (event) => {
  if (event.target.matches('.composer textarea') && event.key === 'Enter' && !event.shiftKey && innerWidth > NARROW) { event.preventDefault(); event.target.form.requestSubmit(); }
});
document.addEventListener('change', (event) => { if (event.target.dataset.move) move(event.target.dataset.move, event.target.value); });
document.addEventListener('dragstart', (event) => { const card = event.target.closest?.('.task'); if (card) event.dataTransfer.setData('text/plain', card.dataset.task); });
document.addEventListener('dragover', (event) => { const column = event.target.closest?.('.column'); document.querySelectorAll('.over').forEach((c) => c !== column && c.classList.remove('over')); if (column) { event.preventDefault(); column.classList.add('over'); } });
document.addEventListener('drop', (event) => { const column = event.target.closest?.('.column'); if (column) { event.preventDefault(); move(event.dataTransfer.getData('text/plain'), column.dataset.drop); } });
addEventListener('hashchange', () => { ui.terminal = false; ui.file = null; if (!document.body.classList.contains('as-phone')) { render(); $('.main').scrollTop = 0; } });

/* ---------- PC ou telemóvel ---------- */
const framed = window.top !== window.self;
function size(phone) {
  document.body.classList.toggle('as-phone', phone);
  $('#bar').innerHTML = `<span>Maquete, dados inventados</span><button aria-pressed="${!phone}">PC</button><button aria-pressed="${phone}">Telemóvel</button>`;
  const [pc, mobile] = $('#bar').querySelectorAll('button');
  pc.onclick = () => size(false); mobile.onclick = () => size(true);
  if (phone) $('#app').innerHTML = `<div class="phone"><iframe title="Maquete em telemóvel" src="${location.pathname}${location.hash}"></iframe></div>`;
  else render();
}
document.body.classList.toggle('framed', framed);
document.body.classList.toggle('narrow', innerWidth <= NARROW);
size(false);
