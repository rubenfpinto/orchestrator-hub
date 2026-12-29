import { useState } from 'react';
import { Link, Navigate, useParams } from 'react-router';
import { api, type Session, type Team } from '../api';
import { ago, tr } from '../i18n';
import { isRunning, useLive } from '../live';
import { ConfirmButton, Dot, Empty, ErrorText, Form, SessionRow, sessionState, useAction } from '../ui';

export function TeamPage() {
  const { teamId } = useParams();
  const team = useLive().teams!.find((t) => t.id === teamId);
  if (!team) return <Navigate to="/" replace />;
  const running = team.sessions.filter(isRunning);
  const recent = team.sessions.filter((s) => !isRunning(s)).slice(0, 10);
  const projects = team.projects.filter((p) => !p.archived);
  return (
    <>
      <header className="page-head">
        <h1>{team.name}</h1>
        <span className="tag"><Dot tone={team.online ? 'ok' : 'off'} /> {team.online ? tr('Online', 'Ligado') : tr('Offline', 'Desligado')}</span>
      </header>
      <section>
        <h2>{tr('Room', 'Sala')}</h2>
        {running.length > 0
          ? <div className="room">{running.map((s) => <Desk key={s.id} team={team} session={s} />)}</div>
          : <Empty>{tr('The room is empty. Start an agent from a project.', 'A sala está vazia. Lance um agente a partir de um projecto.')}</Empty>}
      </section>
      <section>
        <h2>{tr('Projects', 'Projectos')}</h2>
        {projects.length > 0 ? (
          <div className="grid">
            {projects.map((p) => (
              <Link key={p.id} className="card" to={`/teams/${team.id}/projects/${encodeURIComponent(p.id)}`}>
                <strong>{p.name}</strong>
                <small>{tr(`${p.taskCount} pending tasks`, `${p.taskCount} tasks pendentes`)}</small>
              </Link>
            ))}
          </div>
        ) : <Empty>{tr('No projects registered on this PC.', 'Não há projectos registados neste PC.')}</Empty>}
      </section>
      {recent.length > 0 && (
        <section>
          <h2>{tr('Recent sessions', 'Sessões recentes')}</h2>
          <div className="list">{recent.map((s) => <SessionRow key={s.id} team={team} session={s} />)}</div>
        </section>
      )}
      <Manage key={team.id} team={team} />
    </>
  );
}

/** Uma secretária da sala: quem é o agente, em que está a trabalhar e se precisa de alguma coisa. */
function Desk({ team, session }: { team: Team; session: Session }) {
  const state = sessionState(session);
  const agent = team.agents.find((a) => a.id === session.agent)?.label ?? session.agent;
  return (
    <Link className={`desk ${state.tone}`} to={`/teams/${team.id}/sessions/${session.id}`}>
      <span className="avatar" aria-hidden="true">{agent.slice(0, 1)}</span>
      <span className="grow">
        <strong className="ellipsis">{session.title}</strong>
        <small className="ellipsis">{agent}{session.model && ` · ${session.model}`} · {ago(session.createdAt)}</small>
        <span className="desk-state"><Dot tone={state.tone} /> {(state.tone === 'needs' && session.activityMessage) || state.text}</span>
      </span>
    </Link>
  );
}

function Manage({ team }: { team: Team }) {
  const { busy, error, run } = useAction();
  const [name, setName] = useState(team.name);
  return (
    <details>
      <summary>{tr('Manage team', 'Gerir equipa')}</summary>
      <Form onSubmit={() => run(() => api.renameTeam(team.id, name))}>
        <div className="inline">
          <input value={name} onChange={(e) => setName(e.target.value)} maxLength={60} required aria-label={tr('Team name', 'Nome da equipa')} />
          <button disabled={busy || name === team.name}>{tr('Rename', 'Mudar nome')}</button>
        </div>
      </Form>
      <p><small>{tr('Removing the team cuts the access of this PC to the hub. Files on the PC are not changed.', 'Remover a equipa corta o acesso deste PC ao Hub. Os ficheiros do PC não mudam.')}</small></p>
      <ConfirmButton disabled={busy} confirm={tr('Confirm removal', 'Confirmar remoção')} onConfirm={() => run(() => api.removeTeam(team.id))}>
        {tr('Remove team', 'Remover equipa')}
      </ConfirmButton>
      <ErrorText>{error}</ErrorText>
    </details>
  );
}
