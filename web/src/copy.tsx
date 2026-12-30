import { useCallback, useEffect, useState } from 'react';
import { Link, useNavigate } from 'react-router';
import { api, ApiError, type CopyDetail, type IsolatedCopy, type Session, type Team } from './api';
import { tr } from './i18n';
import { isRunning } from './live';
import { ConfirmButton, ErrorText, useAction } from './ui';

/** A cópia isolada de uma sessão: o que falta integrar, e integrar ou apagar. */
export function CopyPanel({ team, session, copy }: { team: Team; session: Session; copy: IsolatedCopy }) {
  const { busy, error, run } = useAction();
  const navigate = useNavigate();
  const [open, setOpen] = useState(false);
  const [detail, setDetail] = useState<CopyDetail | null>(null);
  const [hasWork, setHasWork] = useState(false);
  const running = isRunning(session);
  const load = useCallback(async () => setDetail(await api.copy(team.id, session.id)), [team.id, session.id]);

  // Lê de novo quando o agente pára, porque é aí que se decide.
  useEffect(() => {
    if (open && team.online && !copy.removed) void run(load);
  }, [open, running, team.online, copy.removed, copy.mergedAt, load, run]);

  const integrate = async () => {
    const next = await api.start(team.id, {
      projectId: session.projectId, kind: 'Integrate', agent: session.agent, profile: session.profile,
      model: session.model ?? undefined, effort: session.effort ?? undefined, integrateSessionId: session.id,
    });
    await navigate(`/teams/${team.id}/sessions/${next.id}`);
  };
  const remove = async (force: boolean) => {
    try {
      await api.removeCopy(team.id, session.id, force);
    } catch (e) {
      if (!(e instanceof ApiError) || e.code !== 'copy_has_work') throw e;
      // Segunda confirmação, já a dizer o que se perde.
      setHasWork(true);
      await load();
    }
  };

  if (copy.removed) return <p className="muted">{tr('The isolated copy was deleted', 'A cópia isolada foi apagada')} (<span className="mono">{copy.branch}</span>).</p>;
  const blocked = busy || running || !team.online;
  const lost = detail && [
    detail.commits.length > 0 && `commits (${detail.commits.length})`,
    detail.uncommitted.length > 0 && tr(`uncommitted files (${detail.uncommitted.length})`, `ficheiros por commitar (${detail.uncommitted.length})`),
  ].filter(Boolean).join(tr(' and ', ' e '));
  return (
    <details className="card copy" onToggle={(e) => setOpen(e.currentTarget.open)}>
      <summary>{tr('Isolated copy', 'Cópia isolada')} <span className="mono muted">{copy.branch} → {copy.baseBranch}</span></summary>
      {detail && (
        <>
          <Lines title={tr('Commits to integrate', 'Commits por integrar')} lines={detail.commits} empty={tr('Nothing to integrate.', 'Nada por integrar.')} />
          <Lines title={tr('Changed files', 'Ficheiros alterados')} lines={detail.files} />
          <Lines title={tr('Uncommitted: not included in the integration', 'Por commitar: não entram na integração')} lines={detail.uncommitted} />
          <p><Link to={`/teams/${team.id}/projects/${encodeURIComponent(session.projectId)}?files=${session.id}`}>{tr('See the changes', 'Ver as alterações')}</Link></p>
          {detail.mainBusy && <p className="banner needs">{tr('An agent is working in the main repository:', 'Há um agente a trabalhar no repositório principal:')} {detail.mainBusy}</p>}
          {detail.mainHasChanges && detail.commits.length > 0 && <p className="banner">{tr('The main repository has uncommitted changes. Commit them before integrating.', 'O repositório principal tem alterações por commitar. Faça commit delas antes de integrar.')}</p>}
        </>
      )}
      {running && <p className="muted">{tr('Stop the agent to integrate or delete the copy.', 'Pare o agente para integrar ou apagar a cópia.')}</p>}
      <ErrorText>{error}</ErrorText>
      {hasWork && !running ? (
        <>
          <p className="banner needs">{tr('Deleting this copy loses work that is not integrated', 'Apagar esta cópia perde trabalho por integrar')}{lost && `: ${lost}`}.</p>
          <div className="actions">
            <button onClick={() => setHasWork(false)}>{tr('Keep the copy', 'Manter a cópia')}</button>
            <button className="danger" disabled={blocked} onClick={() => run(() => remove(true))}>{tr('Delete and lose the work', 'Apagar e perder o trabalho')}</button>
          </div>
        </>
      ) : (
        <div className="actions">
          <ConfirmButton disabled={blocked || !detail?.commits.length} confirm={tr(`Confirm merge into ${copy.baseBranch}`, `Confirmar merge no ${copy.baseBranch}`)}
            onConfirm={() => run(() => api.mergeCopy(team.id, session.id))}>{tr('Integrate', 'Integrar')}</ConfirmButton>
          <button disabled={blocked || !detail?.commits.length} onClick={() => run(integrate)}>{tr('Integrate with agent', 'Integrar com agente')}</button>
          <ConfirmButton disabled={blocked} confirm={tr('Confirm deletion', 'Confirmar')} onConfirm={() => run(() => remove(false))}>{tr('Delete copy', 'Apagar cópia')}</ConfirmButton>
        </div>
      )}
    </details>
  );
}

function Lines({ title, lines, empty }: { title: string; lines: string[]; empty?: string }) {
  if (lines.length === 0) return empty ? <p className="muted">{empty}</p> : null;
  return (
    <>
      <span className="label">{title}</span>
      <pre>{lines.join('\n')}</pre>
    </>
  );
}
