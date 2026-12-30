import { useState } from 'react';
import { Navigate, useParams } from 'react-router';
import { Agents } from '../agents';
import { api, type Team } from '../api';
import { tr } from '../i18n';
import { isOpen, useLive } from '../live';
import { Projects } from '../projects';
import { Roles } from '../roles';
import { hasRooms, Rooms } from '../room';
import { ConfirmButton, Dot, Empty, ErrorText, Form, SessionRow, useAction } from '../ui';

export function TeamPage() {
  const { teamId } = useParams();
  const team = useLive().teams!.find((t) => t.id === teamId);
  if (!team) return <Navigate to="/" replace />;
  const logins = team.sessions.filter((s) => s.kind === 'Login' && isOpen(s));
  const recent = team.sessions.filter((s) => !isOpen(s)).slice(0, 10);
  return (
    <>
      <header className="page-head">
        <h1>{team.name}</h1>
        <span className="tag"><Dot tone={team.online ? 'ok' : 'off'} /> {team.online ? tr('Online', 'Ligado') : tr('Offline', 'Desligado')}</span>
        {team.system && <span className="tag">{team.system}</span>}
      </header>
      <section>
        <h2>{tr('Rooms', 'Salas')}</h2>
        {logins.length > 0 && <div className="list">{logins.map((s) => <SessionRow key={s.id} team={team} session={s} />)}</div>}
        {hasRooms(team)
          ? <Rooms team={team} />
          : <Empty>{tr('The rooms are empty. Start an agent from a project.', 'As salas estão vazias. Lance um agente a partir de um projecto.')}</Empty>}
      </section>
      <Projects team={team} />
      {recent.length > 0 && (
        <section>
          <h2>{tr('Recent sessions', 'Sessões recentes')}</h2>
          <div className="list">{recent.map((s) => <SessionRow key={s.id} team={team} session={s} />)}</div>
        </section>
      )}
      <Roles key={`roles-${team.id}`} team={team} />
      <Agents key={`agents-${team.id}`} team={team} />
      <Manage key={team.id} team={team} />
    </>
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
