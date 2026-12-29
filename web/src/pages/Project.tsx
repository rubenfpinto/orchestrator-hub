import { useEffect, useState } from 'react';
import { Link, Navigate, useNavigate, useParams } from 'react-router';
import { api, type Project, type ProjectDetail, type SessionKind, type Task, type Team } from '../api';
import { tr } from '../i18n';
import { isRunning, useLive } from '../live';
import { Empty, ErrorText, Field, Form, Markdown, SessionRow, useAction } from '../ui';

const NOT_READY = 'por-detalhar';

function statusLabel(status: string): string {
  if (status === 'pronta') return tr('Ready', 'Pronta');
  if (status === NOT_READY) return tr('To detail', 'Por detalhar');
  if (status === 'bloqueada') return tr('Blocked', 'Bloqueada');
  return status;
}

export function ProjectPage() {
  const { teamId, projectId } = useParams();
  const team = useLive().teams!.find((t) => t.id === teamId);
  const project = team?.projects.find((p) => p.id === projectId);
  if (!team) return <Navigate to="/" replace />;
  if (!project) return <Navigate to={`/teams/${team.id}`} replace />;
  return <ProjectView key={`${team.id}/${project.id}`} team={team} project={project} />;
}

function ProjectView({ team, project }: { team: Team; project: Project }) {
  const { error, run } = useAction();
  const [detail, setDetail] = useState<ProjectDetail | null>(null);
  const [tab, setTab] = useState<'tasks' | 'context' | 'roadmap'>('tasks');
  const [open, setOpen] = useState<string | null>(null);

  // Lê de novo quando o PC volta a ligar-se ou o número de tasks muda.
  useEffect(() => {
    if (team.online) void run(async () => setDetail(await api.project(team.id, project.id)));
  }, [run, team.id, team.online, project.id, project.taskCount]);

  const running = team.sessions.filter((s) => s.projectId === project.id && isRunning(s));
  const tabs = [['tasks', 'Tasks'], ['context', tr('Context', 'Contexto')], ['roadmap', 'Roadmap']] as const;
  return (
    <>
      <header className="page-head">
        <Link className="back" to={`/teams/${team.id}`}>{team.name}</Link>
        <h1>{project.name}</h1>
        {detail?.branch && <span className="tag mono">{detail.branch}</span>}
      </header>
      {!team.online && <p className="banner">{tr('This PC is offline.', 'Este PC está desligado.')}</p>}
      <ErrorText>{error}</ErrorText>
      {running.length > 0 && <div className="list">{running.map((s) => <SessionRow key={s.id} team={team} session={s} />)}</div>}
      <details className="card" name="launch">
        <summary>{tr('New free session', 'Nova sessão livre')}</summary>
        <Launch team={team} project={project} kind="Free" />
      </details>
      <div className="tabs" role="tablist">
        {tabs.map(([key, label]) => <button key={key} role="tab" aria-selected={tab === key} onClick={() => setTab(key)}>{label}</button>)}
      </div>
      {detail && tab === 'tasks' && (detail.tasks.length > 0 ? (
        <div className="list">
          {detail.tasks.map((task) => (
            <div key={task.file} className="task">
              <button className="row" aria-expanded={open === task.file} onClick={() => setOpen(open === task.file ? null : task.file)}>
                <span className="mono muted">{task.id}</span>
                <span className="grow"><strong>{task.title}</strong></span>
                <span className={`tag ${task.status}`}>{statusLabel(task.status)}</span>
              </button>
              {open === task.file && <TaskView team={team} project={project} task={task} />}
            </div>
          ))}
        </div>
      ) : <Empty>{tr('No pending tasks.', 'Não há tasks pendentes.')}</Empty>)}
      {detail && tab !== 'tasks' && (detail[tab] ? <Markdown text={detail[tab]} /> : <Empty>{tr('This document does not exist yet.', 'Este documento ainda não existe.')}</Empty>)}
    </>
  );
}

function TaskView({ team, project, task }: { team: Team; project: Project; task: Task }) {
  const { error, run } = useAction();
  const [body, setBody] = useState<string | null>(null);
  useEffect(() => {
    void run(async () => setBody((await api.task(team.id, project.id, task.file)).body));
  }, [run, team.id, project.id, task.file]);
  return (
    <div className="task-body">
      <Launch team={team} project={project} kind={task.status === NOT_READY ? 'Detail' : 'Task'} task={task} />
      <ErrorText>{error}</ErrorText>
      {body !== null && <Markdown text={body} />}
    </div>
  );
}

function Launch({ team, project, kind, task }: { team: Team; project: Project; kind: SessionKind; task?: Task }) {
  const { busy, error, run } = useAction();
  const navigate = useNavigate();
  const [agentId, setAgentId] = useState(project.defaultAgent ?? '');
  const [profileId, setProfileId] = useState(project.defaultProfile ?? '');
  const [model, setModel] = useState('');
  const [effort, setEffort] = useState('');
  const agent = team.agents.find((a) => a.id === agentId) ?? team.agents[0];
  if (!agent) return <Empty>{tr('No agent is installed on this PC.', 'Não há agentes instalados neste PC.')}</Empty>;
  const profile = agent.profiles.find((p) => p.id === profileId) ?? agent.profiles[0];

  const start = async () => {
    const session = await api.start(team.id, {
      projectId: project.id, kind, taskFile: task?.file, agent: agent.id, profile: profile?.id ?? '', model: model || undefined, effort: effort || undefined,
    });
    await navigate(`/teams/${team.id}/sessions/${session.id}`);
  };
  const options = (values: string[]) => [<option key="" value="">{tr('Default', 'Predefinido')}</option>, ...values.map((v) => <option key={v}>{v}</option>)];
  return (
    <Form onSubmit={() => run(start)}>
      <div className="fields">
        <Field label={tr('Agent', 'Agente')}>
          <select value={agent.id} onChange={(e) => { setAgentId(e.target.value); setModel(''); setEffort(''); }}>
            {team.agents.map((a) => <option key={a.id} value={a.id}>{a.label}</option>)}
          </select>
        </Field>
        <Field label={tr('Profile', 'Perfil')}>
          <select value={profile?.id} onChange={(e) => setProfileId(e.target.value)}>{agent.profiles.map((p) => <option key={p.id} value={p.id}>{p.label}</option>)}</select>
        </Field>
        <Field label={tr('Model', 'Modelo')}><select value={model} onChange={(e) => setModel(e.target.value)}>{options(agent.models)}</select></Field>
        <Field label={tr('Effort', 'Esforço')}><select value={effort} onChange={(e) => setEffort(e.target.value)}>{options(agent.efforts)}</select></Field>
      </div>
      <ErrorText>{error}</ErrorText>
      <button className="primary" disabled={busy || !team.online}>
        {kind === 'Detail' ? tr('Detail task', 'Detalhar task') : kind === 'Task' ? tr('Start task', 'Iniciar task') : tr('Start session', 'Iniciar sessão')}
      </button>
    </Form>
  );
}
