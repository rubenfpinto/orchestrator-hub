import { useEffect, useState } from 'react';
import { Link, Navigate, useParams, useSearchParams } from 'react-router';
import { api, type Project, type ProjectDetail, type Session, type SessionKind, type Task, type TaskDetail, type Team } from '../api';
import { Board } from '../board';
import { FilesView } from '../files';
import { tr } from '../i18n';
import { Launch } from '../launch';
import { isOpen, isRunning, useLive } from '../live';
import { ManagerButton, PlanView } from '../manager';
import { Empty, ErrorText, Markdown, SessionRow, useAction } from '../ui';

const NOT_READY = 'por-detalhar';
const BLOCKED = 'bloqueada';
/** A página de tasks em que se estava em cada projecto, para voltar a ela depois de abrir uma sessão. */
const taskPages = new Map<string, number>();

function statusLabel(status: string): string {
  if (status === 'pronta') return tr('Ready', 'Pronta');
  if (status === NOT_READY) return tr('To detail', 'Por detalhar');
  if (status === BLOCKED) return tr('Blocked', 'Bloqueada');
  return status;
}

export function ProjectPage() {
  const { teamId, projectId } = useParams();
  const team = useLive().teams!.find((t) => t.id === teamId);
  const project = team?.projects.find((p) => p.id === projectId);
  if (!team) return <Navigate to="/" replace />;
  // Com o PC desligado, o Hub pode ainda não conhecer os projectos (acabou de arrancar): espera por ele.
  if (!project && !team.online) return <p className="banner">{tr('This PC is offline.', 'Este PC está desligado.')}</p>;
  if (!project) return <Navigate to={`/teams/${team.id}`} replace />;
  return <ProjectView key={`${team.id}/${project.id}`} team={team} project={project} />;
}

function ProjectView({ team, project }: { team: Team; project: Project }) {
  const { busy, error, run } = useAction();
  const [detail, setDetail] = useState<ProjectDetail | null>(null);
  /** ?files= abre logo os ficheiros; o valor é a sessão da cópia isolada, ou nada. */
  const files = useSearchParams()[0].get('files');
  const [tab, setTab] = useState<'board' | 'tasks' | 'files' | 'context' | 'roadmap'>(files === null ? 'board' : 'files');
  const [open, setOpen] = useState<string | null>(null);
  const [launching, setLaunching] = useState(false);
  const [wantedPage, setWantedPage] = useState(taskPages.get(`${team.id}/${project.id}`) ?? 0);
  const goTo = (n: number) => {
    taskPages.set(`${team.id}/${project.id}`, n);
    setWantedPage(n);
  };

  // Lê de novo quando o PC volta a ligar-se, ou quando as tasks ou o quadro mudam (o branch pode ser outro).
  const boardState = project.board.map((c) => c.movedAt).join();
  useEffect(() => {
    if (team.online) void run(async () => setDetail(await api.project(team.id, project.id)));
  }, [run, team.id, team.online, project.id, project.taskCount, boardState]);

  const sessions = team.sessions.filter((s) => s.projectId === project.id);
  const running = sessions.filter(isOpen);
  const allCopies = latestCopies(sessions);
  const copies = allCopies.filter((s) => !isRunning(s));
  const tasks = detail?.tasks ?? [];
  const perPage = detail?.tasksPerPage ?? 1;
  const pages = Math.max(1, Math.ceil(tasks.length / perPage));
  const page = Math.min(wantedPage, pages - 1);
  const tabs = [['board', tr('Board', 'Quadro')], ['tasks', 'Tasks'], ['files', tr('Files', 'Ficheiros')], ['context', tr('Context', 'Contexto')], ['roadmap', 'Roadmap']] as const;
  return (
    <>
      <header className="page-head">
        <Link className="back" to={`/teams/${team.id}`}>{team.name}</Link>
        <h1>{project.name}</h1>
        {detail?.branch && <span className="tag mono">{detail.branch}</span>}
        {project.archived && <span className="tag">{tr('Archived', 'Arquivado')}</span>}
        <span className="actions">
          {!project.archived && <ManagerButton team={team} project={project} />}
          <button disabled={busy || !team.online} onClick={() => run(() => api.archiveProject(team.id, project.id, !project.archived))}
            title={tr('An archived project leaves the lists, but stays registered.', 'Um projecto arquivado sai das listas, mas continua registado.')}>
            {project.archived ? tr('Restore', 'Repor') : tr('Archive', 'Arquivar')}
          </button>
        </span>
      </header>
      {!team.online && <p className="banner">{tr('This PC is offline.', 'Este PC está desligado.')}</p>}
      <ErrorText>{error}</ErrorText>
      <PlanView team={team} project={project} />
      {running.length > 0 && <div className="list">{running.map((s) => <SessionRow key={s.id} team={team} session={s} />)}</div>}
      {copies.length > 0 && (
        <section>
          <h2>{tr('Isolated copies', 'Cópias isoladas')}</h2>
          <div className="list">{copies.map((s) => <SessionRow key={s.id} team={team} session={s} />)}</div>
        </section>
      )}
      {detail && !detail.context && (
        <p className="banner">{tr(
          'This project has no CONTEXT.md yet. Start by organising it: the agent proposes the context, the roadmap and the tasks, and changes nothing before you approve.',
          'Este projecto ainda não tem CONTEXT.md. Comece por organizá-lo: o agente propõe o contexto, o roadmap e as tasks, e só mexe depois de aprovar.')}</p>
      )}
      <details className="card" onToggle={(e) => { if (e.target === e.currentTarget) setLaunching(e.currentTarget.open); }}>
        <summary>{tr('New session', 'Nova sessão')}</summary>
        {launching && detail && <NewSession team={team} project={project} detail={detail} />}
      </details>
      <div className="tabs" role="tablist">
        {tabs.map(([key, label]) => <button key={key} role="tab" aria-selected={tab === key} onClick={() => setTab(key)}>{label}</button>)}
      </div>
      {tab === 'board' && <Board places={[{ team, project }]} />}
      {detail && tab === 'tasks' && (tasks.length > 0 ? (
        <>
        <div className="list">
          {tasks.slice(page * perPage, (page + 1) * perPage).map((task) => (
            <div key={task.file} className="task">
              <button className="row" aria-expanded={open === task.file} onClick={() => setOpen(open === task.file ? null : task.file)}>
                <span className="mono muted">{task.id}</span>
                <span className="grow"><strong>{task.title}</strong></span>
                <span className={`tag ${task.status}`}>{statusLabel(task.status)}</span>
              </button>
              {open === task.file && <TaskView team={team} project={project} detail={detail} task={task} />}
            </div>
          ))}
        </div>
        {pages > 1 && (
          <nav className="pager" aria-label={tr('Task pages', 'Páginas de tasks')}>
            <button disabled={page === 0} onClick={() => goTo(page - 1)}>{tr('Previous', 'Anterior')}</button>
            <small>{page * perPage + 1}–{Math.min((page + 1) * perPage, tasks.length)} {tr('of', 'de')} {tasks.length}</small>
            <button disabled={page === pages - 1} onClick={() => goTo(page + 1)}>{tr('Next', 'Seguinte')}</button>
          </nav>
        )}
        </>
      ) : <Empty>{tr('No pending tasks.', 'Não há tasks pendentes.')}</Empty>)}
      {tab === 'files' && <FilesView team={team} project={project} copies={allCopies} initialCopy={files ?? ''} />}
      {detail && (tab === 'context' || tab === 'roadmap') && (detail[tab] ? <Markdown text={detail[tab]} /> : <Empty>{tr('This document does not exist yet.', 'Este documento ainda não existe.')}</Empty>)}
    </>
  );
}

/** Uma sessão por cópia, a mais recente, das cópias que existem. */
function latestCopies(sessions: Session[]): Session[] {
  const latest = new Map<string, Session>();
  for (const s of [...sessions].sort((a, b) => a.createdAt.localeCompare(b.createdAt))) if (s.copy && !s.copy.removed) latest.set(s.copy.branch, s);
  return [...latest.values()].reverse();
}

/** Uma sessão sem task: livre, ou para organizar o projecto. */
function NewSession({ team, project, detail }: { team: Team; project: Project; detail: ProjectDetail }) {
  const [kind, setKind] = useState<SessionKind>(detail.context ? 'Free' : 'Organize');
  const kinds = [
    ['Free', tr('Free session', 'Sessão livre'), tr('The agent waits for your instructions.', 'O agente fica à espera das suas instruções.')],
    ['Organize', tr('Organise the project', 'Organizar o projecto'), tr('It proposes the CONTEXT.md, the tasks and the clean-up. It changes nothing before you approve.', 'Propõe o CONTEXT.md, as tasks e a limpeza. Só mexe depois de aprovar.')],
  ] as const;
  return (
    <>
      <div className="choices" role="radiogroup" aria-label={tr('Type of session', 'Tipo de sessão')}>
        {kinds.map(([value, label, hint]) => (
          <label key={value} className="check">
            <input type="radio" name="session-kind" checked={kind === value} onChange={() => setKind(value)} />
            <span>{label}<small>{hint}</small></span>
          </label>
        ))}
      </div>
      <Launch team={team} project={project} detail={detail} kind={kind} />
    </>
  );
}

function TaskView({ team, project, detail, task }: { team: Team; project: Project; detail: ProjectDetail; task: Task }) {
  const { error, run } = useAction();
  const [loaded, setLoaded] = useState<TaskDetail | null>(null);
  useEffect(() => {
    void run(async () => setLoaded(await api.task(team.id, project.id, task.file)));
  }, [run, team.id, project.id, task.file]);
  return (
    <div className="task-body">
      {task.status === BLOCKED && <p className="banner">{tr('This task is marked as blocked.', 'Esta task está marcada como bloqueada.')}</p>}
      {loaded && <Launch team={team} project={project} detail={detail} kind={task.status === NOT_READY ? 'Detail' : 'Task'} task={task} last={loaded.lastChoice} />}
      <ErrorText>{error}</ErrorText>
      {loaded && <Markdown text={loaded.body} />}
    </div>
  );
}
