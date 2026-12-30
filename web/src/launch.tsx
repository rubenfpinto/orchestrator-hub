import { useEffect, useRef, useState } from 'react';
import { useNavigate } from 'react-router';
import { api, type BoardCard, type LaunchPreview, type ModelOption, type Project, type ProjectDetail, type SessionKind, type StartSession, type Task, type TaskChoice, type Team } from './api';
import { tr } from './i18n';
import { isRunning } from './live';
import { noteText, originText, useModels } from './models';
import { roleName } from './role-name';
import { Empty, ErrorText, Field, Form, sessionTitle, useAction } from './ui';

const isActive = (c: BoardCard) => c.started && (c.column === 'Doing' || c.column === 'Review');

/** Duas tasks em curso no mesmo branch não se impedem uma à outra. */
function sharesBranch(project: Project, file: string | undefined, other: string | null): boolean {
  const branches = [file, other].map((f) => project.board.find((c) => c.file === f && isActive(c))?.branch);
  return !!branches[0] && branches[0] === branches[1];
}

/** A pasta do projecto está com outra task, ou com um agente: uma task nova espera, a não ser que se peça em paralelo. */
export const folderBusy = (team: Team, project: Project, file?: string) =>
  project.board.some((c) => c.file !== file && isActive(c) && !sharesBranch(project, file, c.file))
  || team.sessions.some((s) => s.projectId === project.id && s.kind !== 'Manager' && isRunning(s) && !s.copy && s.taskFile !== file && !sharesBranch(project, file, s.taskFile));

export function ParallelChoice({ checked, onChange }: { checked: boolean; onChange: (value: boolean) => void }) {
  return (
    <label className="check">
      <input type="checkbox" checked={checked} onChange={(e) => onChange(e.target.checked)} />
      <span>
        {tr('Run in parallel', 'Correr em paralelo')}
        <small>{tr('The project folder is in use. Without this, the task waits for it to be free. In parallel, both agents share the same folder and branch: only for small tasks in different files.',
          'A pasta do projecto está ocupada. Sem isto, a task espera que fique livre. Em paralelo, os dois agentes partilham a pasta e o branch: só para tasks pequenas, em ficheiros diferentes.')}</small>
      </span>
    </label>
  );
}

/** O que se ia lançar com as escolhas do momento em que se pediu. */
function Preview({ team, preview, onClose }: { team: Team; preview: LaunchPreview; onClose: () => void }) {
  const dialog = useRef<HTMLDialogElement>(null);
  useEffect(() => { dialog.current?.showModal(); }, []);
  const where = preview.copy
    ? tr(`Isolated copy, on branch ${preview.copy.branch}, from ${preview.copy.baseBranch}.`, `Cópia isolada, no branch ${preview.copy.branch}, a partir do ${preview.copy.baseBranch}.`)
    : preview.branch
      ? tr(`Project folder, on branch ${preview.branch.name}.`, `Pasta do projecto, no branch ${preview.branch.name}.`)
      : tr('Main repository.', 'Repositório principal.');
  return (
    <dialog ref={dialog} className="preview" onClose={onClose}>
      <h2>{tr('Preview', 'Pré-visualização')}</h2>
      <p>{tr('Nothing was started. The paths of the PC are shortened.', 'Nada foi lançado. Os caminhos do PC aparecem abreviados.')} {where} {tr('Role', 'Papel')}: {roleName(team, preview.role)}.</p>
      <h3>{tr('First message', 'Primeira mensagem')}</h3>
      <pre>{preview.firstMessage}</pre>
      <h3>{tr('Instructions', 'Instruções')}</h3>
      <small>{preview.parts.join(' + ')}</small>
      <pre>{preview.instructions}</pre>
      <h3>{tr('Command', 'Comando')}</h3>
      <pre>{preview.command}</pre>
      <button type="button" onClick={() => dialog.current?.close()}>{tr('Close', 'Fechar')}</button>
    </dialog>
  );
}

const launchText = (kind: SessionKind) => ({
  Task: tr('Start task', 'Iniciar task'),
  Review: tr('Start review', 'Iniciar revisão'),
  Detail: tr('Detail task', 'Detalhar task'),
  Organize: tr('Organise project', 'Organizar projecto'),
} as Partial<Record<SessionKind, string>>)[kind] ?? tr('Start session', 'Iniciar sessão');

export function Launch({ team, project, detail, kind, task, last }: { team: Team; project: Project; detail: Pick<ProjectDetail, 'categories' | 'defaultCategories'>; kind: SessionKind; task?: Task; last?: TaskChoice | null }) {
  const { busy, error, run } = useAction();
  const navigate = useNavigate();
  const [agentId, setAgentId] = useState(last?.agent ?? project.defaultAgent ?? '');
  const [profileId, setProfileId] = useState(last?.profile ?? '');
  const [model, setModel] = useState(last?.model ?? '');
  const [effort, setEffort] = useState(last?.effort ?? '');
  const [roleId, setRoleId] = useState(last?.role ?? team.roles.find((r) => r.defaultFor === kind)?.id ?? '');
  const [preview, setPreview] = useState<LaunchPreview | null>(null);
  const [isolated, setIsolated] = useState(false);
  const [categories, setCategories] = useState(() => detail.categories.filter((c) => (last?.categories ?? detail.defaultCategories).includes(c)));
  // Organizar mexe em ficheiros que não estão no git: é sempre no repositório principal.
  const canIsolate = kind !== 'Organize' && kind !== 'Review';
  const [parallel, setParallel] = useState(false);
  const agent = team.agents.find((a) => a.id === agentId) ?? team.agents[0];
  // O que se escolheu; depois, o predefinido do agente e o do projecto.
  const preferred = [profileId, agent?.defaultProfile, agent?.id === project.defaultAgent ? project.defaultProfile : null];
  const profile = preferred.map((id) => agent?.profiles.find((p) => p.id === id)).find(Boolean) ?? agent?.profiles[0];
  const models = useModels(team, project.id, agent, profile?.id);
  if (!agent) return <Empty>{tr('No agent is installed on this PC.', 'Não há agentes instalados neste PC.')}</Empty>;
  // Ao mudar de perfil, uma escolha que a conta nova não tem deixa de valer.
  const chosen = models.models.find((m) => m.value === model);
  const role = team.roles.find((r) => r.id === roleId);
  // O que não se escolhe vem do papel, se a conta o tiver; depois, da conta.
  const ofRole = models.models.find((m) => m.value === role?.model);
  const base = chosen ?? ofRole ?? models.models.find((m) => m.value === models.defaultModel?.value);
  const efforts = base?.efforts.length ? base.efforts : agent.efforts;
  const chosenEffort = efforts.includes(effort) ? effort : '';
  const effortOfRole = role?.effort && efforts.includes(role.effort) ? role.effort : null;
  const defaultEffort = chosen ? chosen.defaultEffort : ofRole ? ofRole.defaultEffort : models.defaultEffort;

  // Ainda não se sabe se a conta tem o modelo da última vez: lançar já usava o predefinido sem avisar.
  const waiting = models.loading && model !== '' && !chosen;
  const inCopy = isolated && canIsolate;
  /** Trabalha no branch da task, na pasta do projecto. */
  const inFolder = !inCopy && (kind === 'Task' || kind === 'Review');
  const mustWait = inFolder && folderBusy(team, project, task?.file);
  const neighbour = inCopy || inFolder ? undefined : team.sessions.find((s) => s.projectId === project.id && isRunning(s) && !s.copy);

  const request: StartSession = {
    projectId: project.id, kind, taskFile: task?.file, agent: agent.id, profile: profile?.id ?? '', model: chosen?.value, effort: chosenEffort || undefined,
    isolated: inCopy, categories, parallel: mustWait && parallel, role: role?.id ?? '',
  };
  const start = async () => {
    const session = await api.start(team.id, request);
    await navigate(`/teams/${team.id}/sessions/${session.id}`);
  };
  const byDefault = tr('Default', 'Predefinido');
  const withValue = (value: string | null | undefined) => (value ? `${byDefault} (${value})` : byDefault);
  const older = models.models.filter((m) => m.older);
  const option = (m: ModelOption) => <option key={m.value} value={m.value}>{m.note ? `${m.label} · ${noteText(m.note)}` : m.label}</option>;
  const origins = [
    !chosen && ofRole && `${tr('model', 'modelo')} ${ofRole.label} (${tr('of the role', 'do papel')})`,
    !chosen && !ofRole && models.defaultModel && `${tr('model', 'modelo')} ${models.defaultModel.label ?? models.defaultModel.value} (${originText(models.defaultModel)})`,
    !chosen && !ofRole && !models.defaultModel && models.source === 'Catalog' && tr('model (chosen by the agent for this account)', 'modelo (escolhido pelo agente para esta conta)'),
    !chosenEffort && effortOfRole && `${tr('effort', 'esforço')} ${effortOfRole} (${tr('of the role', 'do papel')})`,
    !chosenEffort && !effortOfRole && defaultEffort && `${tr('effort', 'esforço')} ${defaultEffort.value} (${originText(defaultEffort)})`,
  ].filter(Boolean);
  return (
    <Form onSubmit={() => run(start)}>
      <div className="fields">
        {team.roles.length > 0 && (
          <Field label={tr('Role', 'Papel')}>
            <select value={role?.id ?? ''} onChange={(e) => { setRoleId(e.target.value); setModel(''); setEffort(''); }}>
              <option value="">{roleName(team, null)}</option>
              {team.roles.filter((r) => r.defaultFor !== 'Manager').map((r) => <option key={r.id} value={r.id}>{roleName(team, r.id)}</option>)}
            </select>
          </Field>
        )}
        <Field label={tr('Agent', 'Agente')}>
          <select value={agent.id} onChange={(e) => { setAgentId(e.target.value); setModel(''); setEffort(''); }}>
            {team.agents.map((a) => <option key={a.id} value={a.id}>{a.label}</option>)}
          </select>
        </Field>
        <Field label={tr('Profile', 'Perfil')}>
          <select value={profile?.id} onChange={(e) => setProfileId(e.target.value)}>{agent.profiles.map((p) => <option key={p.id} value={p.id}>{p.label}</option>)}</select>
        </Field>
        <Field label={tr('Model', 'Modelo')}>
          <select value={chosen?.value ?? ''} onChange={(e) => setModel(e.target.value)}>
            <option value="">{withValue(ofRole?.label ?? models.defaultModel?.label ?? models.defaultModel?.value)}</option>
            {models.models.filter((m) => !m.older).map(option)}
            {older.length > 0 && <optgroup label={tr('Earlier models', 'Modelos anteriores')}>{older.map(option)}</optgroup>}
          </select>
        </Field>
        <Field label={tr('Effort', 'Esforço')}>
          <select value={chosenEffort} disabled={efforts.length === 0} onChange={(e) => setEffort(e.target.value)}>
            <option value="">{withValue(effortOfRole ?? defaultEffort?.value)}</option>
            {efforts.map((e) => <option key={e}>{e}</option>)}
          </select>
        </Field>
      </div>
      {origins.length > 0 && <small>{byDefault}: {origins.join(' · ')}</small>}
      {role?.model && !ofRole && !models.loading && <small>{tr(`This account does not have the model of the role (${role.model}): the default one is used.`, `Esta conta não tem o modelo do papel (${role.model}): é usado o predefinido.`)}</small>}
      {role && !role.canEdit && !agent.canDenyTools && <small>{tr('With this agent, not editing files is only an instruction.', 'Com este agente, não editar ficheiros é só uma instrução.')}</small>}
      {detail.categories.length > 0 && (
        <div className="choices" role="group" aria-label={tr('Instructions', 'Instruções')}>
          <small>{tr('Instructions for the agent, besides the general ones:', 'Instruções para o agente, além das gerais:')}</small>
          {detail.categories.map((category) => (
            <label key={category} className="check">
              <input type="checkbox" checked={categories.includes(category)}
                onChange={(e) => setCategories(e.target.checked ? [...categories, category] : categories.filter((c) => c !== category))} />
              <span>{category}</span>
            </label>
          ))}
        </div>
      )}
      {canIsolate && <label className="check">
        <input type="checkbox" checked={isolated} onChange={(e) => setIsolated(e.target.checked)} />
        <span>
          {tr('Isolated copy', 'Cópia isolada')}
          <small>{tr('The agent works in its own folder and branch, from the last commit. You integrate the work later.', 'O agente trabalha numa pasta e num branch próprios, a partir do último commit. O trabalho é integrado depois.')}</small>
        </span>
      </label>}
      {mustWait && <ParallelChoice checked={parallel} onChange={setParallel} />}
      {neighbour && <small>{tr(
        `Another agent is working in the same folder and branch: ${sessionTitle(neighbour)}. The new one is told about it.`,
        `Há outro agente a trabalhar na mesma pasta e branch: ${sessionTitle(neighbour)}. O novo é avisado disso.`)}</small>}
      <ErrorText>{error}</ErrorText>
      <div className="inline">
        <button className="primary" disabled={busy || !team.online || waiting}>{launchText(kind)}</button>
        <button type="button" disabled={busy || !team.online || waiting} onClick={() => run(async () => setPreview(await api.preview(team.id, request)))}>{tr('Preview', 'Pré-visualizar')}</button>
      </div>
      {preview && <Preview team={team} preview={preview} onClose={() => setPreview(null)} />}
    </Form>
  );
}
