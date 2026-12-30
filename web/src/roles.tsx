import { useEffect, useState } from 'react';
import { api, type Role, type RoleDetail, type Team } from './api';
import { tr } from './i18n';
import { roleName } from './role-name';
import { ConfirmButton, ErrorText, Field, Form, useAction } from './ui';

const MAX_NAME = 60;
const MAX_INSTRUCTIONS = 20_000;

/** Os papéis de um PC: ver e mudar. Valem para os agentes que se lançarem a seguir. */
export function Roles({ team }: { team: Team }) {
  const [open, setOpen] = useState<string | null>(null);
  if (team.roles.length === 0) return null;
  return (
    <details>
      <summary>{tr('Roles', 'Papéis')}</summary>
      <p><small>{tr('A role tells an agent how to work. A change applies to the agents started afterwards on this PC.', 'Um papel diz a um agente como trabalhar. Uma mudança vale para os agentes lançados a seguir neste PC.')}</small></p>
      <div className="list">
        {team.roles.map((role) => (
          <div key={role.id} className="task">
            <button className="row" aria-expanded={open === role.id} onClick={() => setOpen(open === role.id ? null : role.id)}>
              <span className="grow"><strong>{roleName(team, role.id)}</strong><small>{summary(role)}</small></span>
            </button>
            {open === role.id && <RoleForm team={team} id={role.id} />}
          </div>
        ))}
      </div>
    </details>
  );
}

const summary = (role: Role) => [
  role.model ?? tr('model of the account', 'modelo da conta'),
  role.effort && `${tr('effort', 'esforço')} ${role.effort}`,
  !role.canEdit && tr('does not edit files', 'não edita ficheiros'),
].filter(Boolean).join(' · ');

const unique = (values: (string | null)[]) => [...new Set(values.filter((v): v is string => !!v))];

function RoleForm({ team, id }: { team: Team; id: string }) {
  const { busy, error, run } = useAction();
  const [loaded, setLoaded] = useState<RoleDetail | null>(null);
  const [draft, setDraft] = useState<{ name: string; model: string; effort: string; canEdit: boolean; instructions: string } | null>(null);
  const [saved, setSaved] = useState(false);
  const show = (detail: RoleDetail) => {
    setLoaded(detail);
    setDraft({ name: detail.role.name, model: detail.role.model ?? '', effort: detail.role.effort ?? '', canEdit: detail.role.canEdit, instructions: detail.instructions });
  };
  useEffect(() => { void run(async () => show(await api.role(team.id, id))); }, [run, team.id, id]);
  if (!loaded || !draft) return <div className="task-body"><ErrorText>{error}</ErrorText></div>;

  const change = (part: Partial<typeof draft>) => { setSaved(false); setDraft({ ...draft, ...part }); };
  const save = async () => {
    show(await api.saveRole(team.id, id, { ...draft, model: draft.model || null, effort: draft.effort || null, version: loaded.version }));
    setSaved(true);
  };
  const byAccount = tr('Of the account', 'O da conta');
  return (
    <div className="task-body">
      <Form onSubmit={() => run(save)}>
        <div className="fields">
          <Field label={tr('Name', 'Nome')}><input value={draft.name} maxLength={MAX_NAME} required onChange={(e) => change({ name: e.target.value })} /></Field>
          <Field label={tr('Model', 'Modelo')}>
            <select value={draft.model} onChange={(e) => change({ model: e.target.value })}>
              <option value="">{byAccount}</option>
              {unique([...team.agents.flatMap((a) => a.models), loaded.role.model]).map((m) => <option key={m}>{m}</option>)}
            </select>
          </Field>
          <Field label={tr('Effort', 'Esforço')}>
            <select value={draft.effort} onChange={(e) => change({ effort: e.target.value })}>
              <option value="">{byAccount}</option>
              {unique([...team.agents.flatMap((a) => a.efforts), loaded.role.effort]).map((x) => <option key={x}>{x}</option>)}
            </select>
          </Field>
        </div>
        {loaded.role.defaultFor !== 'Manager' && <label className="check">
          <input type="checkbox" checked={draft.canEdit} onChange={(e) => change({ canEdit: e.target.checked })} />
          <span>
            {tr('May edit files', 'Pode editar ficheiros')}
            <small>{tr('Without this, Claude Code loses the editing tools. It can still run commands, and those can change files. For other agents it is only an instruction.',
              'Sem isto, o Claude Code fica sem as ferramentas de edição. Continua a poder correr comandos, que podem mudar ficheiros. Para os outros agentes é só uma instrução.')}</small>
          </span>
        </label>}
        <Field label={tr('Instructions', 'Instruções')}>
          <textarea className="mono instructions" value={draft.instructions} maxLength={MAX_INSTRUCTIONS} onChange={(e) => change({ instructions: e.target.value })} />
        </Field>
        <ErrorText>{error}</ErrorText>
        <div className="inline">
          <button className="primary" disabled={busy || !team.online}>{tr('Save', 'Guardar')}</button>
          {saved && <small role="status">{tr('Saved.', 'Guardado.')}</small>}
        </div>
      </Form>
      {loaded.canRestore && (
        <ConfirmButton disabled={busy || !team.online} confirm={tr('Confirm: the changes are lost', 'Confirmar: perdem-se as mudanças')}
          onConfirm={() => run(async () => { setSaved(false); show(await api.restoreRole(team.id, id)); })}>
          {tr('Back to the original', 'Voltar ao original')}
        </ConfirmButton>
      )}
    </div>
  );
}
