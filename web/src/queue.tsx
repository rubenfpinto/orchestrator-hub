import { Link } from 'react-router';
import { api, type Session, type Team } from './api';
import { tr } from './i18n';
import { isQueued } from './live';
import { roleName } from './role-name';
import { ConfirmButton, ErrorText, sessionState, sessionTitle, useAction } from './ui';

/** Cada PC tem a sua ordem. */
const queueOf = (team: Team) => team.sessions.filter(isQueued).sort((a, b) => (a.queueOrder ?? 0) - (b.queueOrder ?? 0));

export function QueueActions({ team, session }: { team: Team; session: Session }) {
  const { busy, error, run } = useAction();
  const isFirst = queueOf(team)[0]?.id === session.id;
  return (
    <span className="inline">
      <ErrorText>{error}</ErrorText>
      {!isFirst && <button disabled={busy || !team.online} onClick={() => run(() => api.moveToFront(team.id, session.id))}>{tr('Move to front', 'Passar à frente')}</button>}
      <ConfirmButton disabled={busy || !team.online} confirm={tr('Confirm', 'Confirmar')} onConfirm={() => run(() => api.stop(team.id, session.id))}>{tr('Remove', 'Tirar da fila')}</ConfirmButton>
    </span>
  );
}

export function QueueList({ teams }: { teams: Team[] }) {
  return (
    <div className="list">
      {teams.flatMap((team) => queueOf(team).map((session, i) => (
        <div key={session.id} className="queued">
          <Link to={`/teams/${team.id}/sessions/${session.id}`}>
            <strong>{i + 1}. {sessionTitle(session)}</strong>
            <small>{teams.length > 1 && `${team.name} · `}{session.role && `${roleName(team, session.role)} · `}{sessionState(session).text}</small>
          </Link>
          <QueueActions team={team} session={session} />
        </div>
      )))}
    </div>
  );
}
