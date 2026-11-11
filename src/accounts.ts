import { execFile } from 'node:child_process';
import { readFile } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { loadAgents, loadSettings, profileConfigDir, type AgentDef } from './config.ts';
import { buildSpawn, fillTemplate, resolveExecutable } from './command.ts';
import { tr } from './i18n.ts';

const noResponse = () => new Error(tr('no response', 'sem resposta'));

/** Só estes campos saem para a interface (nunca tokens). */
export interface Account {
  loggedIn: boolean | null;
  email: string | null;
  orgName: string | null;
  plan: string | null;
  authMethod: string | null;
  error?: string;
  checkedAt: string;
}

const cache = new Map<string, Account>();
/** ID da organização de cada perfil: só para uso interno (escolher a lista de modelos), não sai para a interface. */
const orgIds = new Map<string, string>();
const TTL = 5 * 60 * 1000;

function cleanEnv(remove: string[]): NodeJS.ProcessEnv {
  const drop = new Set(remove.map((k) => k.toLowerCase()));
  const out: NodeJS.ProcessEnv = {};
  for (const [k, v] of Object.entries(process.env)) if (!drop.has(k.toLowerCase())) out[k] = v;
  return out;
}

function run(file: string, args: string[], env: NodeJS.ProcessEnv): Promise<string> {
  return new Promise((resolve, reject) => {
    execFile(file, args, { env, windowsHide: true, timeout: 20000 }, (err, stdout) => {
      // O "auth status" pode sair com código ≠ 0 quando não há login, mas o JSON vem na mesma.
      if (stdout && String(stdout).trim().startsWith('{')) resolve(String(stdout));
      else reject(err ?? noResponse());
    });
  });
}

/** Saída do comando "probe" do agente (texto, com o stderr), em cache durante 5 minutos. */
const probes = new Map<string, { text: string; at: number }>();

async function probeText(agentId: string, agent: AgentDef, refresh: boolean): Promise<string> {
  const cached = probes.get(agentId);
  if (!refresh && cached && Date.now() - cached.at < TTL) return cached.text;
  const resolved = resolveExecutable(agent.command);
  if (!resolved || !agent.probe) throw new Error(tr('no command', 'sem comando'));
  const settings = await loadSettings();
  const spec = buildSpawn(resolved, agent.probe.args);
  const text = await new Promise<string>((resolve) => {
    execFile(spec.file, spec.args, { env: cleanEnv(settings.envRemove), windowsHide: true, timeout: 20000 }, (_err, stdout, stderr) => resolve(`${stdout}\n${stderr}`));
  });
  if (!text.trim()) throw noResponse();
  probes.set(agentId, { text, at: Date.now() });
  return text;
}

/** O email que o agente escreveu no log dele. Se o formato mudar, a conta aparece só como "com login". */
async function emailFromLog(agent: AgentDef): Promise<string | null> {
  const { emailLog, emailPattern } = agent.probe ?? {};
  if (!emailLog || !emailPattern) return null;
  try {
    const log = await readFile(path.resolve(os.homedir(), emailLog), 'utf8');
    return [...log.matchAll(new RegExp(emailPattern, 'g'))].at(-1)?.[1] ?? null;
  } catch {
    return null;
  }
}

async function checkProbe(agentId: string, agent: AgentDef, refresh: boolean): Promise<Account> {
  const checkedAt = new Date().toISOString();
  const none = { email: null, orgName: null, plan: null, authMethod: null, checkedAt };
  try {
    const text = await probeText(agentId, agent, refresh);
    if (text.includes(agent.probe!.notLoggedIn)) return { loggedIn: false, ...none };
    return { loggedIn: true, ...none, email: await emailFromLog(agent) };
  } catch (e) {
    return { loggedIn: null, ...none, error: (e as Error).message.slice(0, 200) };
  }
}

/** Modelos da conta, a partir das linhas "id<tab>nome" do comando "probe". Sem login, a lista vem vazia. */
export async function probeModels(agentId: string, agent: AgentDef): Promise<Array<{ value: string; label: string }>> {
  if (!agent.probe) return [];
  try {
    const text = await probeText(agentId, agent, false);
    return text.split(/\r?\n/).flatMap((line) => {
      const [value, label] = line.split('\t').map((p) => p.trim());
      return value && label ? [{ value, label }] : [];
    });
  } catch {
    return [];
  }
}

async function check(agentId: string, profileId: string, refresh = false): Promise<Account | null> {
  const { agents } = await loadAgents();
  const agent = agents[agentId];
  const profile = agent?.profiles[profileId];
  if (!agent || !profile) return null;
  if (agent.probe) return checkProbe(agentId, agent, refresh);
  if (!agent.args.status) return null;
  const resolved = resolveExecutable(agent.command);
  if (!resolved) return null;
  const settings = await loadSettings();
  const env = cleanEnv(settings.envRemove);
  const dir = profileConfigDir(profile);
  if (dir && agent.configDirEnv) env[agent.configDirEnv] = dir;
  const spec = buildSpawn(resolved, fillTemplate(agent.args.status, {}));
  const checkedAt = new Date().toISOString();
  try {
    const j = JSON.parse(await run(spec.file, spec.args, env)) as Record<string, unknown>;
    const s = (k: string) => (typeof j[k] === 'string' && j[k] ? (j[k] as string) : null);
    const org = s('orgId');
    if (org) orgIds.set(`${agentId}/${profileId}`, org);
    else orgIds.delete(`${agentId}/${profileId}`);
    return {
      loggedIn: typeof j.loggedIn === 'boolean' ? j.loggedIn : null,
      email: s('email'),
      orgName: s('orgName'),
      plan: s('subscriptionType'),
      authMethod: s('authMethod'),
      checkedAt,
    };
  } catch (e) {
    return { loggedIn: null, email: null, orgName: null, plan: null, authMethod: null, error: (e as Error).message.slice(0, 200), checkedAt };
  }
}

/** Conta de cada perfil, em cache durante 5 minutos (refresh = ignorar a cache). */
export async function listAccounts(refresh: boolean): Promise<Record<string, Account | null>> {
  const { agents } = await loadAgents();
  const jobs: Array<Promise<void>> = [];
  const out: Record<string, Account | null> = {};
  for (const [agentId, agent] of Object.entries(agents)) {
    for (const profileId of Object.keys(agent.profiles)) {
      const key = `${agentId}/${profileId}`;
      const cached = cache.get(key);
      if (!refresh && cached && Date.now() - Date.parse(cached.checkedAt) < TTL) {
        out[key] = cached;
        continue;
      }
      jobs.push(
        check(agentId, profileId, refresh).then((a) => {
          out[key] = a;
          if (a) cache.set(key, a);
        }),
      );
    }
  }
  await Promise.all(jobs);
  return out;
}

/** ID da organização do perfil (corre o "auth status" se ainda não estiver em cache). */
export async function accountOrgId(agentId: string, profileId: string): Promise<string | null> {
  const key = `${agentId}/${profileId}`;
  const cached = cache.get(key);
  if (!cached || Date.now() - Date.parse(cached.checkedAt) >= TTL) {
    const a = await check(agentId, profileId);
    if (a) cache.set(key, a);
  }
  return orgIds.get(key) ?? null;
}

export function forgetAccount(agentId: string, profileId: string): void {
  cache.delete(`${agentId}/${profileId}`);
  probes.delete(agentId);
}
