import { useMemo } from 'react';
import { Link } from 'react-router';
import type { BoardColumn, Project, Session, Team } from './api';
import { tr } from './i18n';
import { isOpen, needsYou } from './live';
import { roleName } from './role-name';
import { deskSvg, windowSvg, type Pose } from './room-art';
import { sessionState, type Tone } from './ui';

/** Quanto tempo se vê na sala um agente que falhou, se ninguém o substituir. */
const FAILED_HOURS = 4;
/** Quantas notas cabem em cada coluna do quadro branco. */
const MAX_NOTES = 6;

const poses: Record<Tone, Pose> = { work: 'work', needs: 'needs', ok: 'done', error: 'error', off: 'queued' };

/** Quem está à secretária: os agentes abertos e os que falharam há pouco sem ninguém ter continuado o trabalho. */
function seated(sessions: Session[]): Session[] {
  const since = Date.now() - FAILED_HOURS * 3_600_000;
  return sessions
    .filter((s) => s.kind !== 'Login' && (isOpen(s) || (s.status === 'Failed' && new Date(s.endedAt ?? s.createdAt).getTime() > since
      && !sessions.some((o) => o.createdAt > s.createdAt && o.projectId === s.projectId && o.taskFile === s.taskFile))))
    // O gestor fica sempre no primeiro lugar.
    .sort((a, b) => Number(b.kind === 'Manager') - Number(a.kind === 'Manager') || a.createdAt.localeCompare(b.createdAt));
}

/** Uma sala por projecto com alguém lá dentro. */
export function Rooms({ team }: { team: Team }) {
  const people = seated(team.sessions);
  return team.projects
    .map((project) => ({ project, sessions: people.filter((s) => s.projectId === project.id) }))
    .filter(({ sessions }) => sessions.length > 0)
    .sort((a, b) => Number(b.sessions.some(needsYou)) - Number(a.sessions.some(needsYou)))
    .map(({ project, sessions }) => <Room key={project.id} team={team} project={project} sessions={sessions} />);
}

export const hasRooms = (team: Team) => seated(team.sessions).length > 0;

function Room({ team, project, sessions }: { team: Team; project: Project; sessions: Session[] }) {
  const working = sessions.filter((s) => s.usesSlot).length;
  const names = sessions.map((s) => (s.role ? roleName(team, s.role) : tr('Agent', 'Agente')));
  /** Dois do mesmo papel distinguem-se por um número. */
  const nameOf = (name: string, i: number) => (names.filter((n) => n === name).length > 1 ? `${name} ${names.slice(0, i + 1).filter((n) => n === name).length}` : name);
  return (
    <section className="room" aria-label={tr(`Room of ${project.name}`, `Sala de ${project.name}`)}>
      <div className="wall">
        <span className="window" dangerouslySetInnerHTML={{ __html: windowSvg }} />
        <h2>
          <Link to={`/teams/${team.id}/projects/${encodeURIComponent(project.id)}`}>{project.name}</Link>
          <small>{tr(`${working} working · limit ${project.agentLimit}`, `${working} a trabalhar · limite ${project.agentLimit}`)}</small>
        </h2>
        <Whiteboard team={team} project={project} />
      </div>
      <div className="floor">{sessions.map((s, i) => <Desk key={s.id} team={team} session={s} name={nameOf(names[i]!, i)} />)}</div>
    </section>
  );
}

/** O quadro branco: quantas tasks há em cada coluna. Abre o quadro do projecto. */
function Whiteboard({ team, project }: { team: Team; project: Project }) {
  const columns: [BoardColumn, string][] = [['Todo', tr('To do', 'Por fazer')], ['Doing', tr('In progress', 'Em curso')], ['Review', tr('In review', 'Em revisão')], ['Done', tr('Done', 'Concluída')]];
  return (
    <Link className="whiteboard" to={`/teams/${team.id}/projects/${encodeURIComponent(project.id)}`} aria-label={tr(`Board of ${project.name}`, `Quadro de ${project.name}`)}>
      {columns.map(([id, name]) => {
        const count = project.board.filter((c) => c.column === id).length;
        return (
          <span key={id}>
            {name} {count}
            <span className="notes" aria-hidden="true">{Array.from({ length: Math.min(count, MAX_NOTES) }, (_, i) => <i key={i} />)}</span>
          </span>
        );
      })}
    </Link>
  );
}

function Desk({ team, session, name }: { team: Team; session: Session; name: string }) {
  const state = sessionState(session);
  const pose = poses[state.tone];
  // Só se desenha de novo quando muda o estado: senão, as animações recomeçavam a cada novidade do PC.
  const drawing = useMemo(() => ({ __html: deskSvg(session.id, session.role, pose) }), [session.id, session.role, pose]);
  const agent = team.agents.find((a) => a.id === session.agent)?.label ?? session.agent;
  // O nome do projecto já está na parede.
  const work = session.title.startsWith(`${session.projectName} · `) ? session.title.slice(session.projectName.length + 3) : null;
  return (
    <Link className={`desk ${state.tone} ${session.kind === 'Manager' ? 'lead' : ''}`} to={`/teams/${team.id}/sessions/${session.id}`}>
      <span dangerouslySetInnerHTML={drawing} />
      <strong>{name}</strong>
      <span className="state">{(state.tone === 'needs' && session.activityMessage) || state.text}</span>
      <small>{work ?? (session.kind === 'Manager' ? tr('Divides the work and follows it', 'Divide o trabalho e acompanha-o') : session.kind === 'Organize' ? tr('Organising the project', 'A organizar o projecto') : tr('Free session', 'Sessão livre'))}</small>
      <small>{agent}{session.model && ` · ${session.model}`}</small>
    </Link>
  );
}
