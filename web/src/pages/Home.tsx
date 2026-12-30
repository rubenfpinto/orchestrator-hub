import { useState } from 'react';
import { Link } from 'react-router';
import { api, type Team } from '../api';
import { ago, tr } from '../i18n';
import { isQueued, isRunning, needsYou, useLive } from '../live';
import { Dot, Empty, ErrorText, SessionRow, useAction } from '../ui';
import { QueueList } from '../queue';
import { UsageToday } from '../usage';

export function Home() {
  const teams = useLive().teams!;
  const running = teams.flatMap((team) => team.sessions.filter(isRunning).map((session) => ({ team, session })));
  const attention = running.filter((r) => needsYou(r.session));
  const others = running.filter((r) => !needsYou(r.session));
  return (
    <>
      <header className="page-head"><h1>{tr('Overview', 'Visão geral')}</h1></header>
      {attention.length > 0 && (
        <section>
          <h2>{tr('Needs you', 'Precisa de si')}</h2>
          <div className="list">{attention.map((r) => <SessionRow key={r.session.id} {...r} showTeam />)}</div>
        </section>
      )}
      <section>
        <h2>{tr('Agents at work', 'Agentes em curso')}</h2>
        {others.length > 0
          ? <div className="list">{others.map((r) => <SessionRow key={r.session.id} {...r} showTeam />)}</div>
          : <Empty>{tr('No agents running. Open a team to start one.', 'Nenhum agente a correr. Abra uma equipa para lançar um.')}</Empty>}
      </section>
      {teams.some((team) => team.sessions.some(isQueued)) && (
        <section>
          <h2>{tr('Queue', 'Fila')}</h2>
          <QueueList teams={teams} />
        </section>
      )}
      <section>
        <h2>{tr('Teams', 'Equipas')}</h2>
        <div className="grid">{teams.map((team) => <TeamCard key={team.id} team={team} />)}</div>
        <AddTeam />
      </section>
      <UsageToday teams={teams} />
    </>
  );
}

function TeamCard({ team }: { team: Team }) {
  const running = team.sessions.filter(isRunning).length;
  const projects = team.projects.filter((p) => !p.archived).length;
  return (
    <Link className="card" to={`/teams/${team.id}`}>
      <strong><Dot tone={team.online ? 'ok' : 'off'} /> {team.name}</strong>
      <small>
        {team.online
          ? tr(`${running} running · ${projects} projects`, `${running} a correr · ${projects} projectos`)
          : `${tr('Offline', 'Desligado')}${team.lastSeenAt ? ` · ${ago(team.lastSeenAt)}` : ''}`}
      </small>
    </Link>
  );
}

function AddTeam() {
  const { busy, error, run } = useAction();
  const [code, setCode] = useState<string | null>(null);
  return (
    <div className="stack">
      {code && (
        <div className="card">
          <p>{tr('On the new PC, run the runner installer and enter:', 'No novo PC, execute o instalador do runner e introduza:')}</p>
          <small>{tr('Hub address', 'Endereço do hub')}</small>
          <code className="wrap">{location.origin}</code>
          <small>{tr('Code', 'Código')}</small>
          <code className="wrap">{code}</code>
          <small>{tr('The code works once and expires in a few minutes.', 'O código serve uma vez e expira dentro de minutos.')}</small>
        </div>
      )}
      <ErrorText>{error}</ErrorText>
      <button disabled={busy} onClick={() => run(async () => setCode((await api.pairingCode()).code))}>
        {code ? tr('New code', 'Novo código') : tr('Add PC', 'Adicionar PC')}
      </button>
    </div>
  );
}
