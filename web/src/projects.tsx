import { useCallback, useEffect, useState } from 'react';
import { Link } from 'react-router';
import { api, type Project, type Team } from './api';
import { tr } from './i18n';
import { isRunning } from './live';
import { Empty, ErrorText, useAction } from './ui';

/** Os projectos de um PC. Os arquivados só aparecem a pedido, ou se tiverem agentes a correr. */
export function Projects({ team }: { team: Team }) {
  const [all, setAll] = useState(false);
  const archived = team.projects.filter((p) => p.archived).length;
  const shown = team.projects.filter((p) => all || !p.archived || team.sessions.some((s) => s.projectId === p.id && isRunning(s)));
  return (
    <section>
      <h2>{tr('Projects', 'Projectos')}</h2>
      {shown.length > 0
        ? <div className="grid">{shown.map((p) => <ProjectCard key={p.id} team={team} project={p} />)}</div>
        : <Empty>{archived > 0 ? tr('All projects are archived.', 'Todos os projectos estão arquivados.') : tr('No projects registered on this PC.', 'Não há projectos registados neste PC.')}</Empty>}
      {archived > 0 && (
        <p><button aria-pressed={all} onClick={() => setAll(!all)}>
          {all ? tr('Hide archived', 'Esconder arquivados') : tr(`Show archived (${archived})`, `Mostrar arquivados (${archived})`)}
        </button></p>
      )}
      <AddProject team={team} />
    </section>
  );
}

function ProjectCard({ team, project }: { team: Team; project: Project }) {
  return (
    <Link className="card" to={`/teams/${team.id}/projects/${encodeURIComponent(project.id)}`}>
      <strong>{project.name} {project.archived && <span className="tag">{tr('Archived', 'Arquivado')}</span>}</strong>
      <small>{tr(`${project.taskCount} pending tasks`, `${project.taskCount} tasks pendentes`)}</small>
    </Link>
  );
}

/** As pastas do PC por registar. Só são pedidas quando isto se abre. */
function AddProject({ team }: { team: Team }) {
  const { busy, error, run } = useAction();
  const [open, setOpen] = useState(false);
  const [folders, setFolders] = useState<string[] | null>(null);
  const load = useCallback(async () => setFolders(await api.projectFolders(team.id)), [team.id]);
  useEffect(() => {
    if (open && team.online) void run(load);
  }, [open, team.online, load, run]);
  const add = async (folder: string) => {
    await api.addProject(team.id, folder);
    await load();
  };
  return (
    <details onToggle={(e) => setOpen(e.currentTarget.open)}>
      <summary>{tr('Add project', 'Adicionar projecto')}</summary>
      <p><small>{tr('Folders of the projects folder of this PC that are not registered yet. Adding one does not change its files.', 'Pastas da pasta de projectos deste PC que ainda não estão registadas. Adicionar uma não altera os seus ficheiros.')}</small></p>
      <ErrorText>{error}</ErrorText>
      {folders?.length === 0 && <Empty>{tr('All folders are already registered.', 'Todas as pastas já estão registadas.')}</Empty>}
      {folders && folders.length > 0 && (
        <div className="list">
          {folders.map((folder) => (
            <div key={folder} className="folder">
              <span className="grow ellipsis">{folder}</span>
              <button disabled={busy || !team.online} aria-label={tr(`Add ${folder}`, `Adicionar ${folder}`)} onClick={() => run(() => add(folder))}>{tr('Add', 'Adicionar')}</button>
            </div>
          ))}
        </div>
      )}
    </details>
  );
}
