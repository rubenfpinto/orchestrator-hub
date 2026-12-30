import { useEffect, useState } from 'react';
import { Link, useNavigate } from 'react-router';
import { api, type ManagerPlan, type PlanDetail, type PlanStep, type Project, type Team } from './api';
import { tr } from './i18n';
import { isRunning } from './live';
import { roleName } from './role-name';
import { ConfirmButton, Dot, ErrorText, Markdown, useAction, type Tone } from './ui';

const stepState = (step: PlanStep): [Tone, string] => ({
  Pending: ['off', tr('Not started', 'Por começar')],
  Queued: ['off', tr('In the queue', 'Na fila')],
  Running: ['work', tr('Working', 'A trabalhar')],
  Waiting: ['needs', tr('Stopped without finishing', 'Parou sem acabar')],
  Done: ['ok', step.kind === 'Review' ? tr('Reviewed', 'Revista') : tr('Ready, not integrated yet', 'Pronta, por integrar')],
  Completed: ['ok', tr('Integrated', 'Integrada')],
  Failed: ['error', tr('Ended before finishing', 'Terminou sem acabar')],
} satisfies Record<PlanStep['state'], [Tone, string]>)[step.state] as [Tone, string];

/** Abre a conversa com o gestor. Cria-a na primeira vez; fresh deixa a anterior e começa outra. */
export function ManagerButton({ team, project, fresh = false }: { team: Team; project: Project; fresh?: boolean }) {
  const { busy, error, run } = useAction();
  const navigate = useNavigate();
  const open = team.sessions.find((s) => s.kind === 'Manager' && s.projectId === project.id && isRunning(s));
  const go = async () => navigate(`/teams/${team.id}/sessions/${(open ?? await api.openManager(team.id, project.id, fresh)).id}`, { replace: fresh });
  return (
    <>
      <button className={fresh ? '' : 'primary'} disabled={busy || !team.online} onClick={() => run(go)}>
        {fresh ? tr('New conversation', 'Nova conversa') : tr('Talk to the manager', 'Falar com o gestor')}
      </button>
      <ErrorText>{error}</ErrorText>
    </>
  );
}

/** O plano do gestor: por aprovar, em curso, ou com uma task por concluir. */
export function PlanView({ team, project }: { team: Team; project: Project }) {
  const { plan } = project;
  if (!plan || plan.status === 'Stopped' || plan.status === 'Complete') return null;
  // Outro plano é outra decisão: não herda nada do que se via no anterior.
  return plan.status === 'Proposed' ? <Proposal key={plan.id} team={team} project={project} plan={plan} /> : <Progress key={plan.id} team={team} project={project} plan={plan} />;
}

interface Props { team: Team; project: Project; plan: ManagerPlan }

function Proposal({ team, project, plan }: Props) {
  const { busy, error, run } = useAction();
  const [detail, setDetail] = useState<PlanDetail | null>(null);
  useEffect(() => { if (team.online) void run(async () => setDetail(await api.plan(team.id, project.id))); }, [run, team.id, team.online, project.id]);
  // Só se aprova o que está à vista, com o texto das tasks novas.
  const ready = detail?.plan.id === plan.id;
  return (
    <div className="banner needs request">
      <strong>{tr('The manager proposes a plan', 'O gestor propõe um plano')}</strong>
      <div className="parts">
        <Markdown text={plan.summary} />
        <Steps team={team} plan={plan} texts={ready ? detail.newTasks : {}} />
      </div>
      <small>{tr('Once approved, the manager starts these agents in this order and asks for corrections by itself. Integrating is always your decision. To change something, write to the manager.',
        'Depois de aprovado, o gestor lança estes agentes por esta ordem e pede correcções sozinho. Integrar é sempre decisão sua. Para mudar alguma coisa, escreva ao gestor.')}</small>
      <ErrorText>{error}</ErrorText>
      <div className="actions">
        <button className="primary" disabled={busy || !team.online || !ready} onClick={() => run(() => api.approvePlan(team.id, project.id, plan.id))}>{tr('Approve plan', 'Aprovar plano')}</button>
        <button disabled={busy || !team.online} onClick={() => run(() => api.stopPlan(team.id, project.id, plan.id))}>{tr('Discard', 'Descartar')}</button>
      </div>
    </div>
  );
}

function Progress({ team, project, plan }: Props) {
  const { busy, error, run } = useAction();
  const done = plan.steps.filter((s) => s.state === 'Completed' || (s.state === 'Done' && s.kind === 'Review')).length;
  return (
    <>
      {plan.integrate && <Integration team={team} project={project} plan={plan} file={plan.integrate} />}
      <details className="card plan">
        <summary>{tr(`Plan in progress: ${done} of ${plan.steps.length} steps complete`, `Plano em curso: ${done} de ${plan.steps.length} passos completos`)}</summary>
        <Steps team={team} plan={plan} />
        <ErrorText>{error}</ErrorText>
        <ConfirmButton disabled={busy || !team.online} confirm={tr('Confirm: no new agent starts', 'Confirmar: não arranca mais nenhum agente')} onConfirm={() => run(() => api.stopPlan(team.id, project.id, plan.id))}>
          {tr('Stop plan', 'Parar plano')}
        </ConfirmButton>
        <small>{tr('The agents already at work continue.', 'Os agentes que já estão a trabalhar continuam.')}</small>
      </details>
    </>
  );
}

function Steps({ team, plan, texts = {} }: { team: Team; plan: ManagerPlan; texts?: Record<number, string> }) {
  return (
    <ol className="steps">
      {plan.steps.map((step) => {
        const [tone, state] = stepState(step);
        const text = texts[step.number];
        return (
          <li key={step.number}>
            <strong>{step.kind === 'Review' ? tr(`Review: ${step.title}`, `Rever: ${step.title}`) : step.title}</strong>
            <small>{[roleName(team, step.role), step.model, step.effort && `${tr('effort', 'esforço')} ${step.effort}`,
              step.newTask && tr('new task', 'task nova'), step.parallel && tr('in parallel with the previous one', 'em paralelo com o anterior')].filter(Boolean).join(' · ')}</small>
            {(plan.status === 'Approved' || step.state !== 'Pending') && (
              <small><Dot tone={tone} /> {step.sessionId ? <Link to={`/teams/${team.id}/sessions/${step.sessionId}`}>{state}</Link> : state}</small>
            )}
            {text && <details><summary>{tr('Text of the task', 'Texto da task')}</summary><Markdown text={text} /></details>}
          </li>
        );
      })}
    </ol>
  );
}

function Integration({ team, project, plan, file }: Props & { file: string }) {
  const { busy, error, run } = useAction();
  const card = project.board.find((c) => c.file === file);
  const title = plan.steps.find((s) => s.taskFile === file)?.title ?? file;
  return (
    <div className="banner needs request">
      <strong>{tr(`The manager asks you to complete: ${title}`, `O gestor pede para concluir: ${title}`)}</strong>
      <small>{card?.branch && card.baseBranch
        ? tr(`Integrates ${card.branch} into ${card.baseBranch} and deletes the task file, in one commit. Nothing is pushed. The agents of the task are closed.`,
          `Integra o ${card.branch} no ${card.baseBranch} e apaga o ficheiro da task, num só commit. Não faz push. Os agentes da task são fechados.`)
        : tr('Deletes the task file. The agents of the task are closed.', 'Apaga o ficheiro da task. Os agentes da task são fechados.')}</small>
      <ErrorText>{error}</ErrorText>
      <div className="actions">
        <button className="primary" disabled={busy || !team.online} onClick={() => run(() => api.moveTask(team.id, project.id, file, 'Done'))}>{tr('Complete task', 'Concluir task')}</button>
        <Link to={`/teams/${team.id}/projects/${encodeURIComponent(project.id)}?files=`}>{tr('See the changes', 'Ver as alterações')}</Link>
      </div>
    </div>
  );
}
