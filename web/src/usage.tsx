import type { DailyUsage, Team, TokenUsage } from './api';
import { language, tr } from './i18n';
import { roleName } from './role-name';

/** Entrada que não veio da cache + escrita na cache + saída: é o que mais pesa no plano. */
export const newTokens = (u: TokenUsage) => u.input + u.cacheWrite + u.output;

const compact = new Intl.NumberFormat(language === 'pt' ? 'pt-PT' : 'en', { maximumSignificantDigits: 3 });
const exact = new Intl.NumberFormat(language === 'pt' ? 'pt-PT' : 'en');

export function shortTokens(n: number): string {
  if (n < 1000) return String(n);
  return n < 999_500 ? `${compact.format(n / 1000)} k` : `${compact.format(n / 1_000_000)} M`;
}

function details(u: TokenUsage): string {
  const lines: [string, number][] = [
    [tr('New input', 'Entrada nova'), u.input],
    [tr('Cache writes', 'Escrita na cache'), u.cacheWrite],
    [tr('Output', 'Saída'), u.output],
    [tr('Cache reads (much cheaper)', 'Lida da cache (muito mais barata)'), u.cacheRead],
    [tr('Model responses', 'Respostas do modelo'), u.responses],
  ];
  return [...lines.map(([label, n]) => `${label}: ${exact.format(n)}`), ...(u.model ? [`${tr('Model', 'Modelo')}: ${u.model}`] : [])].join('\n');
}

export const SessionUsage = ({ usage }: { usage: TokenUsage }) => (
  <span className="tag" title={details(usage)}>
    {shortTokens(newTokens(usage))} {tr('new tokens', 'tokens novos')} · {tr('context', 'contexto')} {shortTokens(usage.context)}
  </span>
);

const localDay = () => {
  const now = new Date();
  return [now.getFullYear(), now.getMonth() + 1, now.getDate()].map((n) => String(n).padStart(2, '0')).join('-');
};

const total = (day: DailyUsage) => day.profiles.reduce((sum, p) => sum + newTokens(p.tokens), 0);
const dayText = (day: string) => new Date(`${day}T00:00`).toLocaleDateString(language === 'pt' ? 'pt-PT' : 'en', { weekday: 'short', day: 'numeric', month: 'short' });

/** Tokens novos por projecto, hoje, e o total de cada um dos últimos dias. */
export function UsageHistory({ teams }: { teams: Team[] }) {
  const today = localDay();
  const all = teams.flatMap((team) => [...(team.usage ? [team.usage] : []), ...team.usageBefore].map((day) => ({ team, day })));
  if (all.length === 0) return null;
  const projects = all.filter(({ day }) => day.day === today)
    .flatMap(({ team, day }) => (day.projects ?? []).map((p) => ({ team, name: team.projects.find((x) => x.id === p.projectId)?.name ?? p.projectId, ...p })));
  // O mesmo papel em PCs diferentes conta junto, a não ser que lhe tenham dado outro nome.
  const roles = new Map<string, number>();
  for (const { team, day } of all.filter((d) => d.day.day === today))
    for (const r of day.roles ?? []) roles.set(roleName(team, r.role), (roles.get(roleName(team, r.role)) ?? 0) + newTokens(r.tokens));
  const days = [...new Set(all.map(({ day }) => day.day))].sort().reverse()
    .map((day) => ({ day, tokens: all.filter((d) => d.day.day === day).reduce((sum, d) => sum + total(d.day), 0) }));
  const table = (first: string, rows: { key: string; label: string; note?: string; tokens: number }[]) => (
    <table className="usage">
      <thead><tr><th>{first}</th><th>{tr('New tokens', 'Tokens novos')}</th></tr></thead>
      <tbody>{rows.map((r) => <tr key={r.key}><td>{r.label}{r.note && <><br /><small>{r.note}</small></>}</td><td title={exact.format(r.tokens)}>{shortTokens(r.tokens)}</td></tr>)}</tbody>
    </table>
  );
  return (
    <section>
      <h2>{tr('Usage', 'Uso')}</h2>
      {projects.length > 0 && table(tr('Today, per project', 'Hoje, por projecto'),
        projects.map((p) => ({ key: `${p.team.id}/${p.projectId}`, label: p.name, note: teams.length > 1 ? p.team.name : undefined, tokens: newTokens(p.tokens) })))}
      {roles.size > 0 && table(tr('Today, per role', 'Hoje, por papel'), [...roles].sort((a, b) => b[1] - a[1]).map(([label, tokens]) => ({ key: label, label, tokens })))}
      {table(tr('Per day', 'Por dia'), days.map((d) => ({ key: d.day, label: d.day === today ? tr('Today', 'Hoje') : dayText(d.day), tokens: d.tokens })))}
    </section>
  );
}

/** O que os agentes gastaram hoje, por PC e perfil. Um PC desligado desde ontem não conta. */
export function UsageToday({ teams }: { teams: Team[] }) {
  const today = localDay();
  const rows = teams.flatMap((team) => (team.usage?.day === today ? team.usage.profiles.map((p) => ({ team, ...p })) : []));
  if (rows.length === 0) return null;
  return (
    <section>
      <h2>{tr('Usage today', 'Uso hoje')}</h2>
      <table className="usage">
        <thead>
          <tr><th>{tr('Profile', 'Perfil')}</th><th>{tr('New tokens', 'Tokens novos')}</th><th>{tr('Cache reads', 'Da cache')}</th></tr>
        </thead>
        <tbody>
          {rows.map(({ team, agent, profile, conversations, tokens }) => {
            const a = team.agents.find((x) => x.id === agent);
            return (
              <tr key={`${team.id}/${agent}/${profile}`}>
                <td>
                  {a?.label ?? agent} · {a?.profiles.find((p) => p.id === profile)?.label ?? profile}
                  <br /><small>{teams.length > 1 && `${team.name} · `}{tr('Conversations', 'Conversas')}: {conversations}</small>
                </td>
                <td title={details(tokens)}>{shortTokens(newTokens(tokens))}</td>
                <td>{shortTokens(tokens.cacheRead)}</td>
              </tr>
            );
          })}
        </tbody>
      </table>
      <small>{tr('Only sessions started here. New = input outside the cache, cache writes and output, which weigh most on the plan.', 'Só das sessões lançadas aqui. Novos = entrada fora da cache, escrita na cache e saída, o que mais pesa no plano.')}</small>
    </section>
  );
}
