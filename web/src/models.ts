import { useEffect, useState } from 'react';
import { api, type Agent, type DefaultValue, type ModelList, type Team } from './api';
import { tr } from './i18n';

/** Os modelos do perfil escolhido. Enquanto o PC não responde (loading) ou se falhar, fica a lista do agents.json. */
export function useModels(team: Team, projectId: string, agent: Agent | undefined, profileId: string | undefined): ModelList & { loading: boolean } {
  const [loaded, setLoaded] = useState<{ key: string; list: ModelList | null } | null>(null);
  const agentId = agent?.id;
  const key = `${agentId}/${profileId}`;
  useEffect(() => {
    if (!agentId || !profileId || !team.online) return;
    let current = true;
    api.models(team.id, projectId, agentId, profileId).then((list) => { if (current) setLoaded({ key, list }); }, () => { if (current) setLoaded({ key, list: null }); });
    return () => { current = false; };
  }, [team.id, team.online, projectId, agentId, profileId, key]);
  const done = loaded?.key === key;
  if (done && loaded.list) return { ...loaded.list, loading: false };
  const models = (agent?.models ?? []).map((m) => ({ value: m, label: m, older: false, note: null, efforts: [], defaultEffort: null }));
  return { source: 'Configuration', models, defaultModel: null, defaultEffort: null, loading: !done };
}

export function originText(value: DefaultValue): string {
  const from = {
    Environment: tr('ANTHROPIC_MODEL variable', 'variável ANTHROPIC_MODEL'),
    OrchestratorProject: tr('project settings in the Orchestrator', 'definições do projecto no Orchestrator'),
    RepositoryLocal: tr('repository .claude/settings.local.json', '.claude/settings.local.json do repositório'),
    Repository: tr('repository .claude/settings.json', '.claude/settings.json do repositório'),
    Profile: tr('profile settings', 'definições do perfil'),
    Recommended: tr('recommended for the model', 'recomendado para o modelo'),
  }[value.from];
  return value.forModel ? `${from}, ${tr('for this model', 'para este modelo')}` : from;
}

export const noteText = (note: string) => (/credit/i.test(note) ? tr('credits outside the plan', 'créditos à parte do plano') : note);
