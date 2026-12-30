import { useEffect, useState } from 'react';
import { api, type AccountLimits, type Session, type Team } from '../api';
import { tr } from '../i18n';
import { isQueued, useLive } from '../live';
import { QueueList } from '../queue';
import { Empty, ErrorText, useAction } from '../ui';
import { UsageHistory } from '../usage';

const HIGHEST = 50;

function Limit({ name, note, used, max, disabled, inner = false, onChange }: {
  name: string; note?: string; used: number; max: number; disabled: boolean; inner?: boolean; onChange: (max: number) => Promise<unknown>;
}) {
  const { busy, error, run } = useAction();
  const step = (by: number, label: string, text: string) => (
    <button aria-label={`${label}: ${name}`} disabled={disabled || busy || max + by < 1 || max + by > HIGHEST} onClick={() => run(() => onChange(max + by))}>{text}</button>
  );
  return (
    <div className={`limit ${inner ? 'inner' : ''}`}>
      <span className="grow">
        <strong>{name}</strong>
        <small>{note && `${note} · `}{tr(`${used} working`, `${used} a trabalhar`)}</small>
        <ErrorText>{error}</ErrorText>
      </span>
      <span className="stepper">{step(-1, tr('One less', 'Menos um'), '−')}<output>{max}</output>{step(1, tr('One more', 'Mais um'), '+')}</span>
    </div>
  );
}

/** As contas que os perfis usam, com o nome de cada perfil: o hub não sabe de quem são. */
function accountsOf(teams: Team[]) {
  const accounts = new Map<string, string[]>();
  for (const team of teams) {
    for (const agent of team.agents) {
      for (const profile of agent.profiles) {
        if (!profile.account) continue;
        const name = `${agent.label} · ${profile.label}${teams.length > 1 ? ` (${team.name})` : ''}`;
        accounts.set(profile.account, [...(accounts.get(profile.account) ?? []), name]);
      }
    }
  }
  return [...accounts];
}

export function LimitsPage() {
  const teams = useLive().teams!;
  const { error, run } = useAction();
  const [limits, setLimits] = useState<AccountLimits | null>(null);
  const load = async () => setLimits(await api.accountLimits());
  useEffect(() => { void run(load); }, [run]);
  const working = (test: (s: Session, team: Team) => boolean) => teams.reduce((n, team) => n + team.sessions.filter((s) => s.usesSlot && test(s, team)).length, 0);
  const accounts = accountsOf(teams);
  return (
    <>
      <header className="page-head"><h1>{tr('Limits', 'Limites')}</h1></header>
      <p>{tr(
        'How many agents can work at the same time. The rest waits in the queue. An agent that is waiting for you does not count, and continues as soon as you answer.',
        'Quantos agentes podem trabalhar ao mesmo tempo. Os outros esperam na fila. Um agente à sua espera não conta, e continua assim que lhe responder.')}</p>
      <section>
        <h2>{tr('Queue', 'Fila')}</h2>
        {teams.some((t) => t.sessions.some(isQueued)) ? <QueueList teams={teams} /> : <Empty>{tr('Nobody is waiting.', 'Ninguém está à espera.')}</Empty>}
      </section>
      <section>
        <h2>{tr('PCs and projects', 'PCs e projectos')}</h2>
        <div className="list">
          {teams.filter((team) => team.agentLimit > 0).flatMap((team) => [
            <Limit key={team.id} name={team.name} note={team.online ? 'PC' : tr('PC, offline', 'PC, desligado')} disabled={!team.online} max={team.agentLimit}
              used={working((_, t) => t === team)} onChange={(max) => api.setLimit(team.id, null, max)} />,
            ...team.projects.filter((p) => !p.archived).map((p) => (
              <Limit key={`${team.id}/${p.id}`} inner name={p.name} disabled={!team.online} max={p.agentLimit}
                used={working((s, t) => t === team && s.projectId === p.id)} onChange={(max) => api.setLimit(team.id, p.id, max)} />
            )),
          ])}
        </div>
      </section>
      <section>
        <h2>{tr('Accounts', 'Contas')}</h2>
        <ErrorText>{error}</ErrorText>
        {limits && accounts.length > 0 && (
          <div className="list">
            {accounts.map(([account, names]) => (
              <Limit key={account} name={names.join(', ')} note={tr('all PCs together', 'todos os PCs juntos')} disabled={false} max={limits.accounts[account] ?? limits.default}
                used={working((s) => s.account === account)} onChange={async (max) => { await api.setAccountLimit(account, max); await load(); }} />
            ))}
          </div>
        )}
        {accounts.length === 0 && <Empty>{tr('No account known yet.', 'Ainda não se conhece nenhuma conta.')}</Empty>}
      </section>
      <UsageHistory teams={teams} />
    </>
  );
}
