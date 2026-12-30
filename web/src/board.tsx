import { useEffect, useRef, useState, type CSSProperties, type DragEvent } from 'react';
import { Link } from 'react-router';
import { api, type BoardCard, type BoardColumn, type Project, type Session, type StartSession, type Task, type TaskDetail, type Team } from './api';
import { tr } from './i18n';
import { folderBusy, Launch, ParallelChoice } from './launch';
import { isOpen } from './live';
import { roleName } from './role-name';
import { Dot, ErrorText, sessionState, useAction } from './ui';

export interface Place { team: Team; project: Project }
type Column = BoardColumn | 'Off';
interface Item extends Place { key: string; column: Column; task: Pick<Task, 'file' | 'id' | 'title'>; card?: BoardCard; session?: Session }
/** O que se pediu e ainda não se fez. */
interface Move { item: Item; to: 'Doing' | 'Review' | 'Done' }

const columns = (): [Column, string][] => [
  ['Off', tr('Not on the board', 'Fora do quadro')],
  ['Todo', tr('To do', 'Por fazer')],
  ['Doing', tr('In progress', 'Em curso')],
  ['Review', tr('In review', 'Em revisão')],
  ['Done', tr('Done', 'Concluída')],
];

const taskName = (task: Item['task']) => `${task.id} ${task.title}`.trim();

function itemsOf({ team, project }: Place): Item[] {
  const item = (task: Item['task'], card?: BoardCard): Item => ({
    team, project, task, card, key: `${team.id}/${project.id}/${task.file}`, column: card?.column ?? 'Off',
    session: team.sessions.filter((s) => s.projectId === project.id && s.taskFile === task.file && !s.copy).sort((a, b) => b.createdAt.localeCompare(a.createdAt))[0],
  });
  return [
    ...project.readyTasks.filter((t) => !project.board.some((c) => c.file === t.file)).map((t) => item(t)),
    ...project.board.map((c) => item(c, c)),
  ];
}

/** O quadro de um projecto, ou de vários ao mesmo tempo. */
export function Board({ places, hues }: { places: Place[]; hues?: Map<Project, number> }) {
  const { error, run } = useAction();
  const [shown, setShown] = useState<Column>('Doing');
  const [over, setOver] = useState<Column | null>(null);
  const [move, setMove] = useState<Move | null>(null);
  const items = places.flatMap(itemsOf);
  const names = columns();

  const ask = (item: Item, to: Column) => {
    if (to === item.column || !item.team.online) return;
    setMove(null);
    if (to === 'Off' || to === 'Todo') void run(() => api.moveTask(item.team.id, item.project.id, item.task.file, to === 'Off' ? null : to));
    else setMove({ item, to });
  };
  const drop = (event: DragEvent, column: Column) => {
    event.preventDefault();
    setOver(null);
    const item = items.find((i) => i.key === event.dataTransfer.getData('text/plain'));
    if (item) ask(item, column);
  };
  return (
    <>
      <ErrorText>{error}</ErrorText>
      <div className="tabs columns-tabs" role="tablist">
        {names.map(([id, name]) => <button key={id} role="tab" aria-selected={shown === id} onClick={() => setShown(id)}>{name} {items.filter((i) => i.column === id).length}</button>)}
      </div>
      <div className="board">
        {names.map(([id, name]) => {
          const list = items.filter((i) => i.column === id);
          return (
            <section key={id} className={`column ${id === 'Off' ? 'off' : ''} ${shown === id ? 'shown' : ''} ${over === id ? 'over' : ''}`}
              onDragOver={(e) => { e.preventDefault(); setOver(id); }} onDragLeave={() => setOver(null)} onDrop={(e) => drop(e, id)}>
              <h2>{name}<span>{list.length}</span></h2>
              {list.map((item) => <Card key={item.key} item={item} hue={hues?.get(item.project)} onMove={(to) => ask(item, to)} onReview={() => setMove({ item, to: 'Review' })} />)}
              {list.length === 0 && <small>{tr('No tasks.', 'Sem tasks.')}</small>}
            </section>
          );
        })}
      </div>
      {move && <Notice key={`${move.item.key}/${move.to}`} move={move} onClose={() => setMove(null)} />}
    </>
  );
}

export const ProjectTag = ({ name, hue }: { name: string; hue: number }) => (
  <span className="project-tag"><i style={{ '--hue': `hsl(${hue} 55% 62%)` } as CSSProperties} />{name}</span>
);

function Card({ item, hue, onMove, onReview }: { item: Item; hue?: number; onMove: (to: Column) => void; onReview: () => void }) {
  const { team, project, task, card, session } = item;
  const state = session && sessionState(session);
  return (
    <article className="board-card" draggable={team.online} onDragStart={(e) => e.dataTransfer.setData('text/plain', item.key)}>
      {hue !== undefined && <ProjectTag name={project.name} hue={hue} />}
      <strong>{taskName(task)}</strong>
      {card?.branch && item.column !== 'Done' && <small className="mono">{card.branch}</small>}
      {session && state && <Link to={`/teams/${team.id}/sessions/${session.id}`}><Dot tone={state.tone} />{state.text}</Link>}
      {item.column === 'Review' && !(session && isOpen(session) && session.kind === 'Review') && (
        <button disabled={!team.online} onClick={onReview}>{tr('Review with an agent', 'Rever com um agente')}</button>
      )}
      <select value={item.column} disabled={!team.online} aria-label={tr(`Move ${task.title}`, `Mover ${task.title}`)} onChange={(e) => onMove(e.target.value as Column)}>
        {columns().map(([id, name]) => <option key={id} value={id}>{name}</option>)}
      </select>
    </article>
  );
}

function Notice({ move: { item, to }, onClose }: { move: Move; onClose: () => void }) {
  const { team, project, task, card } = item;
  const { busy, error, run } = useAction();
  if (to !== 'Done') return <LaunchNotice item={item} kind={to === 'Doing' ? 'Task' : 'Review'} onClose={onClose} />;
  return (
    <div className="board-notice" role="alertdialog" aria-label={tr('Complete task', 'Concluir task')}>
      <p><strong>{tr(`Complete ${taskName(task)}?`, `Concluir ${taskName(task)}?`)}</strong></p>
      <p>{card?.branch && card.baseBranch
        ? tr(`Integrates ${card.branch} into ${card.baseBranch} and deletes the task file, in one commit. Nothing is pushed. The agents of the task are closed.`,
          `Integra o ${card.branch} no ${card.baseBranch} e apaga o ficheiro da task, num só commit. Não faz push. Os agentes da task são fechados.`)
        : tr('Deletes the task file. The agents of the task are closed.', 'Apaga o ficheiro da task. Os agentes da task são fechados.')}</p>
      <ErrorText>{error}</ErrorText>
      <div className="actions">
        <button className="primary" disabled={busy || !team.online} onClick={() => run(async () => { await api.moveTask(team.id, project.id, task.file, 'Done'); onClose(); })}>{tr('Complete', 'Concluir')}</button>
        <button disabled={busy} onClick={onClose}>{tr('Cancel', 'Cancelar')}</button>
      </div>
    </div>
  );
}

/** Lança com as escolhas da última vez quando a contagem acaba, se não se cancelar. */
function LaunchNotice({ item, kind, onClose }: { item: Item; kind: 'Task' | 'Review'; onClose: () => void }) {
  const { team, project, task, card } = item;
  const { busy, error, run } = useAction();
  const [detail, setDetail] = useState<TaskDetail | null>(null);
  const [parallel, setParallel] = useState(false);
  /** Null = ainda a contar. */
  const [stopped, setStopped] = useState<'paused' | 'choosing' | null>(null);
  const occupied = folderBusy(team, project, task.file);

  useEffect(() => {
    // Se não se conseguir ler a task, não se lança nada às cegas.
    void run(async () => setDetail(await api.task(team.id, project.id, task.file)));
  }, [run, team.id, project.id, task.file]);

  const last = kind === 'Task' ? detail?.lastChoice : detail?.lastReviewChoice;
  const agent = team.agents.find((a) => a.id === (last?.agent ?? project.defaultAgent)) ?? team.agents[0];
  // Se o agente ou o perfil da última vez já não existirem, o modelo dele também não vale.
  const same = agent?.id === last?.agent && agent?.profiles.some((p) => p.id === last?.profile);
  const wanted = same ? last?.profile : agent?.id === project.defaultAgent && project.defaultProfile ? project.defaultProfile : agent?.defaultProfile;
  const profile = agent?.profiles.find((p) => p.id === wanted) ?? agent?.profiles[0];

  const role = team.roles.find((r) => r.id === last?.role) ?? (last?.role === '' ? undefined : team.roles.find((r) => r.defaultFor === kind));
  const model = (same && last?.model) || (role?.model && agent?.models.includes(role.model) ? role.model : null);

  const launch = () => run(async () => {
    setStopped('paused');
    if (!agent || !profile) return;
    const request: StartSession = {
      projectId: project.id, kind, taskFile: task.file, agent: agent.id, profile: profile.id, parallel: occupied && parallel,
      model: (same && last?.model) || undefined, effort: (same && last?.effort) || undefined, categories: last?.categories ?? undefined, role: role?.id ?? '',
    };
    await api.start(team.id, request);
    onClose();
  });
  const latest = useRef(launch);
  useEffect(() => { latest.current = launch; });
  const counting = !!detail && !!agent && !stopped && team.online;
  useEffect(() => {
    if (!counting) return;
    const timer = setTimeout(() => void latest.current(), team.launchDelaySeconds * 1000);
    return () => clearTimeout(timer);
  }, [counting, team.launchDelaySeconds]);

  if (stopped === 'choosing') return <ChooseAgent item={item} kind={kind} detail={detail} onClose={onClose} />;
  return (
    <div className="board-notice" role="alertdialog" aria-label={tr('Start an agent', 'Lançar um agente')}>
      <p><strong>{kind === 'Task' ? tr(`Start an agent for ${taskName(task)}`, `Lançar um agente para ${taskName(task)}`) : tr(`Start a reviewer for ${taskName(task)}`, `Lançar um revisor para ${taskName(task)}`)}</strong></p>
      {agent
        ? <p className="muted">{[roleName(team, role?.id), agent.label, profile?.label, model, same && last?.effort].filter(Boolean).join(' · ')}</p>
        : <p>{tr('No agent is installed on this PC.', 'Não há agentes instalados neste PC.')}</p>}
      {occupied && <ParallelChoice checked={parallel} onChange={(value) => { setParallel(value); setStopped('paused'); }} />}
      {counting && <div className="countdown"><i style={{ animationDuration: `${team.launchDelaySeconds}s` }} /></div>}
      <ErrorText>{error}</ErrorText>
      <div className="actions">
        <button className="primary" disabled={busy || !detail || !agent || !team.online} onClick={() => void launch()}>{tr('Launch now', 'Lançar já')}</button>
        <button disabled={busy || !detail || !agent} onClick={() => setStopped('choosing')}>{tr('Choose agent', 'Escolher agente')}</button>
        {card?.started && item.column !== (kind === 'Task' ? 'Doing' : 'Review') && (
          <button disabled={busy || !team.online} onClick={() => { setStopped('paused'); void run(async () => { await api.moveTask(team.id, project.id, task.file, kind === 'Task' ? 'Doing' : 'Review'); onClose(); }); }}>{tr('Only move', 'Só mover')}</button>
        )}
        <button disabled={busy} onClick={onClose}>{tr('Cancel', 'Cancelar')}</button>
      </div>
    </div>
  );
}

/** O formulário completo, com modelos, instruções e pré-visualização. */
function ChooseAgent({ item, kind, detail, onClose }: { item: Item; kind: 'Task' | 'Review'; detail: TaskDetail | null; onClose: () => void }) {
  const { team, project } = item;
  const { error, run } = useAction();
  const dialog = useRef<HTMLDialogElement>(null);
  const [categories, setCategories] = useState<{ categories: string[]; defaultCategories: string[] } | null>(null);
  useEffect(() => {
    dialog.current?.showModal();
    void run(async () => setCategories(await api.project(team.id, project.id)));
  }, [run, team.id, project.id]);
  return (
    <dialog ref={dialog} className="preview" onClose={(e) => { if (e.target === e.currentTarget) onClose(); }}>
      <h2>{taskName(item.task)}</h2>
      <ErrorText>{error}</ErrorText>
      {detail && categories && <Launch team={team} project={project} detail={categories} kind={kind} task={detail.task} last={kind === 'Task' ? detail.lastChoice : detail.lastReviewChoice} />}
      <button type="button" onClick={() => dialog.current?.close()}>{tr('Cancel', 'Cancelar')}</button>
    </dialog>
  );
}
