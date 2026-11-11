import { readdir, readFile, stat } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { accountOrgId, probeModels } from './accounts.ts';
import { getAgent, loadProject, profileConfigDir } from './config.ts';
import { paths } from './paths.ts';
import { tr } from './i18n.ts';

/**
 * Modelos e efforts que um perfil pode usar, e o que acontece quando se deixa "por omissão".
 *
 * No Claude Code:
 * - a lista vem da cópia local do catálogo de modelos que ele próprio guarda por conta
 *   (<pasta de config>/cache/model-catalog/<orgId>-…-cc.json); é uma cache interna, por isso
 *   se não existir ou mudar de formato cai-se na lista do agents.json;
 * - o modelo e o effort por omissão vêm das definições, pela ordem em que o Claude Code as aplica:
 *   projects/<X>/settings.json do Orchestrator (vai por --settings), .claude/settings.local.json e
 *   .claude/settings.json do repo, e settings.json da pasta do perfil. Sem nada definido, o effort
 *   é o recomendado do modelo e o modelo é o que o Claude Code escolher para a conta.
 */

export interface ModelOption {
  /** O que se passa em --model (o alias quando há, ex.: "opus"). */
  value: string;
  label: string;
  /** Modelos mais antigos (ficam num grupo à parte). */
  older: boolean;
  note: string | null;
  efforts: string[];
  /** Effort usado se se deixar "por omissão" com este modelo. */
  defaultEffort: Setting | null;
}

export interface Setting {
  value: string;
  /** De onde vem (ex.: "settings.json do perfil", "recomendado do modelo"). */
  from: string;
}

export interface ModelsInfo {
  source: 'catalog' | 'agent' | 'agents.json';
  models: ModelOption[];
  /** Modelo usado se se deixar "por omissão"; null = o Claude Code escolhe conforme a conta. */
  defaultModel: (Setting & { label: string }) | null;
  /** Effort por omissão quando o modelo também fica por omissão. */
  defaultEffort: Setting | null;
}

interface CatalogModel {
  id: string;
  name?: string;
  section?: string;
  badge?: { message?: string };
  runtime?: { effort_levels?: string[]; default_effort?: string };
}

interface Catalog {
  models: CatalogModel[];
  aliases: Record<string, string>;
}

interface ClaudeSettings {
  model?: unknown;
  effortLevel?: unknown;
  modelSettings?: Record<string, { effortLevel?: unknown }>;
}

async function readJsonFile<T>(file: string): Promise<T | null> {
  try {
    return JSON.parse((await readFile(file, 'utf8')).replace(/^﻿/, '')) as T;
  } catch {
    return null;
  }
}

async function readCatalog(configBase: string, orgId: string | null): Promise<Catalog | null> {
  const dir = path.join(configBase, 'cache', 'model-catalog');
  let names: string[];
  try {
    names = (await readdir(dir)).filter((f) => f.endsWith('-cc.json'));
  } catch {
    return null;
  }
  // O da organização da conta; se não se souber, o mais recente.
  let pick = orgId ? names.find((f) => f.startsWith(`${orgId}-`)) : undefined;
  if (!pick && names.length) {
    const withTime = await Promise.all(names.map(async (f) => ({ f, t: (await stat(path.join(dir, f))).mtimeMs })));
    pick = withTime.sort((a, b) => b.t - a.t)[0].f;
  }
  if (!pick) return null;
  const raw = await readJsonFile<{ catalog?: { config?: { models?: CatalogModel[]; provider_alias_targets?: Record<string, { default?: string }> } } }>(path.join(dir, pick));
  const models = raw?.catalog?.config?.models;
  if (!Array.isArray(models) || !models.length) return null;
  const aliases: Record<string, string> = {};
  for (const [alias, t] of Object.entries(raw?.catalog?.config?.provider_alias_targets ?? {})) {
    if (typeof t?.default === 'string') aliases[alias] = t.default;
  }
  return { models: models.filter((m) => typeof m?.id === 'string'), aliases };
}

const str = (v: unknown): string | null => (typeof v === 'string' && v.trim() ? v.trim() : null);

/** "opus" → "claude-opus-5-5"; tira o sufixo "[1m]". */
function resolveModelId(value: string, cat: Catalog | null): string {
  const base = value.replace(/\[[^\]]*\]$/, '');
  return cat?.aliases[base] ?? base;
}

export async function profileModels(agentId: string, profileId: string, projectId?: string): Promise<ModelsInfo> {
  const agent = await getAgent(agentId);
  const fallbackEfforts = agent.efforts ?? [];
  const fallback: ModelsInfo = {
    source: 'agents.json',
    models: (agent.models ?? []).map((m) => ({ value: m, label: m, older: false, note: null, efforts: fallbackEfforts, defaultEffort: null })),
    defaultModel: null,
    defaultEffort: null,
  };
  if (agent.probe) {
    const listed = await probeModels(agentId, agent);
    if (listed.length) {
      return { ...fallback, source: 'agent', models: listed.map((m) => ({ ...m, older: false, note: null, efforts: fallbackEfforts, defaultEffort: null })) };
    }
  }
  if (agent.usage !== 'claude-transcript') return fallback;

  const profile = agent.profiles[profileId];
  const configBase = (profile ? profileConfigDir(profile) : null) ?? process.env.CLAUDE_CONFIG_DIR ?? path.join(os.homedir(), '.claude');

  // Definições, da mais forte para a mais fraca.
  const layers: Array<{ from: string; s: ClaudeSettings | null }> = [];
  if (projectId) {
    layers.push({ from: tr('project settings.json in the Orchestrator', 'settings.json do projecto no Orchestrator'), s: await readJsonFile(path.join(paths.projects(), projectId, 'settings.json')) });
    try {
      const repo = (await loadProject(projectId)).repoPath;
      layers.push({ from: tr('repository .claude/settings.local.json', '.claude/settings.local.json do repo'), s: await readJsonFile(path.join(repo, '.claude', 'settings.local.json')) });
      layers.push({ from: tr('repository .claude/settings.json', '.claude/settings.json do repo'), s: await readJsonFile(path.join(repo, '.claude', 'settings.json')) });
    } catch {
      /* projecto desconhecido: só as do perfil */
    }
  }
  layers.push({ from: tr('profile settings.json', 'settings.json do perfil'), s: await readJsonFile(path.join(configBase, 'settings.json')) });

  const cat = await readCatalog(configBase, await accountOrgId(agentId, profileId).catch(() => null));

  const effortFor = (modelId: string | null): Setting | null => {
    for (const { from, s } of layers) {
      const perModel = modelId ? str(s?.modelSettings?.[modelId]?.effortLevel) : null;
      if (perModel) return { value: perModel, from: tr(`${from}, for this model`, `${from}, para este modelo`) };
      const general = str(s?.effortLevel);
      if (general) return { value: general, from };
    }
    const m = modelId ? cat?.models.find((x) => x.id === modelId) : undefined;
    const rec = str(m?.runtime?.default_effort);
    return rec ? { value: rec, from: tr('recommended for the model', 'recomendado do modelo') } : null;
  };

  let defaultModel: ModelsInfo['defaultModel'] = null;
  const envModel = str(process.env.ANTHROPIC_MODEL);
  for (const { from, s } of [...(envModel ? [{ from: tr('ANTHROPIC_MODEL variable', 'variável ANTHROPIC_MODEL'), s: { model: envModel } }] : []), ...layers]) {
    const m = str(s?.model);
    if (m) {
      const id = resolveModelId(m, cat);
      const name = cat?.models.find((x) => x.id === id)?.name;
      defaultModel = { value: m, from, label: name ? `${name} (${m})` : m };
      break;
    }
  }

  if (!cat) {
    return { ...fallback, defaultModel, defaultEffort: defaultModel ? effortFor(resolveModelId(defaultModel.value, null)) : null };
  }

  const aliasOf = new Map(Object.entries(cat.aliases).map(([alias, id]) => [id, alias]));
  const models: ModelOption[] = cat.models.map((m) => {
    const older = m.section !== 'main';
    const alias = older ? undefined : aliasOf.get(m.id);
    const badge = str(m.badge?.message);
    return {
      value: alias ?? m.id,
      label: older ? `${m.name ?? m.id} (${m.id})` : (m.name ?? m.id),
      older,
      note: badge && /credit/i.test(badge) ? tr('credits outside the plan', 'créditos à parte do plano') : badge,
      efforts: Array.isArray(m.runtime?.effort_levels) && m.runtime!.effort_levels!.length ? m.runtime!.effort_levels! : [],
      defaultEffort: effortFor(m.id),
    };
  });
  return {
    source: 'catalog',
    models,
    defaultModel,
    defaultEffort: defaultModel ? effortFor(resolveModelId(defaultModel.value, cat)) : null,
  };
}
