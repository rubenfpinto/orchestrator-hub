import { useCallback, useEffect, useState } from 'react';
import { useNavigate } from 'react-router';
import { api, type Account, type Agent, type Profile, type Team } from './api';
import { tr } from './i18n';
import { isRunning } from './live';
import { ErrorText, Form, useAction } from './ui';

const MAX_LABEL = 60;

/** Os agentes de um PC e os perfis (contas) de cada um. As contas só são pedidas ao PC quando isto se abre. */
export function Agents({ team }: { team: Team }) {
  const { busy, error, run } = useAction();
  const [open, setOpen] = useState(false);
  const [accounts, setAccounts] = useState<Account[] | null>(null);
  const load = useCallback(async (refresh: boolean) => setAccounts(await api.accounts(team.id, refresh)), [team.id]);
  // Quando um login acaba, a conta pode ser outra.
  const logins = team.sessions.filter((s) => s.kind === 'Login' && isRunning(s)).length;
  const profiles = team.agents.reduce((n, a) => n + a.profiles.length, 0);
  useEffect(() => {
    if (open && team.online) void run(() => load(false));
  }, [open, team.online, logins, profiles, load, run]);

  return (
    <details onToggle={(e) => { if (e.target === e.currentTarget) setOpen(e.currentTarget.open); }}>
      <summary>{tr('Agents and accounts', 'Agentes e contas')}</summary>
      <p><small>{tr('Each profile is an account, with its own login on this PC.', 'Cada perfil é uma conta, com o seu próprio login neste PC.')}</small></p>
      <ErrorText>{error}</ErrorText>
      {team.agents.map((agent) => <AgentProfiles key={agent.id} team={team} agent={agent} accounts={accounts} loading={busy} />)}
      <button disabled={busy || !team.online} onClick={() => run(() => load(true))}>{busy ? tr('Checking accounts…', 'A ver as contas…') : tr('Refresh accounts', 'Actualizar contas')}</button>
    </details>
  );
}

function AgentProfiles({ team, agent, accounts, loading }: { team: Team; agent: Agent; accounts: Account[] | null; loading: boolean }) {
  const { busy, error, run } = useAction();
  const [label, setLabel] = useState('');
  const create = async () => {
    await api.createProfile(team.id, agent.id, label);
    setLabel('');
  };
  return (
    <section>
      <h2>{agent.label}</h2>
      <div className="list">
        {agent.profiles.map((profile) => (
          <ProfileRow key={profile.id} team={team} agent={agent} profile={profile} loading={loading && !accounts}
            account={accounts?.find((a) => a.agent === agent.id && a.profile === profile.id)} />
        ))}
      </div>
      {agent.canAddProfiles && (
        <Form onSubmit={() => run(create)}>
          <div className="inline">
            <input value={label} onChange={(e) => setLabel(e.target.value)} maxLength={MAX_LABEL} required
              placeholder={tr('New profile name', 'Nome do novo perfil')} aria-label={tr('New profile name', 'Nome do novo perfil')} />
            <button disabled={busy || !team.online || !label.trim()}>{tr('Add', 'Adicionar')}</button>
          </div>
        </Form>
      )}
      <ErrorText>{error}</ErrorText>
    </section>
  );
}

function ProfileRow({ team, agent, profile, account, loading }: { team: Team; agent: Agent; profile: Profile; account?: Account; loading: boolean }) {
  const { busy, error, run } = useAction();
  const navigate = useNavigate();
  const [name, setName] = useState<string | null>(null);
  const disabled = busy || !team.online;
  const rename = async () => {
    await api.renameProfile(team.id, agent.id, profile.id, name!);
    setName(null);
  };
  const login = async () => {
    const session = await api.loginProfile(team.id, agent.id, profile.id);
    await navigate(`/teams/${team.id}/sessions/${session.id}`);
  };
  return (
    <div className="profile">
      {name === null ? (
        <>
          <span className="grow">
            <strong>{profile.label}</strong> {agent.defaultProfile === profile.id && <span className="tag">{tr('Default', 'Predefinido')}</span>}
            <br /><small><AccountText account={account} loading={loading} /></small>
          </span>
          <span className="actions">
            <button disabled={disabled} onClick={() => run(login)}>{tr('Log in', 'Fazer login')}</button>
            <button disabled={disabled} onClick={() => setName(profile.label)}>{tr('Rename', 'Mudar nome')}</button>
            {agent.profiles.length > 1 && agent.defaultProfile !== profile.id
              && <button disabled={disabled} onClick={() => run(() => api.setDefaultProfile(team.id, agent.id, profile.id))}>{tr('Make default', 'Predefinir')}</button>}
          </span>
        </>
      ) : (
        <Form onSubmit={() => run(rename)}>
          <div className="inline">
            <input autoFocus value={name} onChange={(e) => setName(e.target.value)} maxLength={MAX_LABEL} required aria-label={tr('Profile name', 'Nome do perfil')} />
            <button disabled={disabled || !name.trim()}>{tr('Save', 'Guardar')}</button>
            <button type="button" onClick={() => setName(null)}>{tr('Cancel', 'Cancelar')}</button>
          </div>
        </Form>
      )}
      <ErrorText>{error}</ErrorText>
    </div>
  );
}

function AccountText({ account, loading }: { account?: Account; loading: boolean }) {
  if (loading) return tr('Checking the account…', 'A ver a conta…');
  if (!account) return tr('This agent does not report its account', 'Este agente não indica a conta');
  if (account.loggedIn === null) return tr('The account could not be read', 'Não foi possível ver a conta');
  if (!account.loggedIn) return <span className="warn">{tr('Not logged in', 'Sem login')}</span>;
  return [account.email ?? tr('Logged in', 'Com login'), account.organization, account.plan].filter(Boolean).join(' · ');
}
