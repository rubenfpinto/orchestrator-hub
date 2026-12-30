import { useEffect, useState, type ReactNode } from 'react';
import { api, type ChangedFile, type FileText, type Project, type ProjectChanges, type Session, type Team } from './api';
import { tr } from './i18n';
import { Empty, ErrorText, Field } from './ui';

type View = 'changes' | 'all';

/** Lê ao abrir e sempre que key muda; uma resposta atrasada de outra key é ignorada. */
function useLoaded<T>(key: string, load: () => Promise<T>): { value: T | null; error: string | null } {
  const [state, setState] = useState<{ key: string; value: T | null; error: string | null }>({ key: '', value: null, error: null });
  useEffect(() => {
    let stopped = false;
    load().then(
      (value) => { if (!stopped) setState({ key, value, error: null }); },
      (e: Error) => { if (!stopped) setState({ key, value: null, error: e.message }); },
    );
    return () => { stopped = true; };
    // load muda a cada desenho; o que conta é a key.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [key]);
  return state.key === key ? state : { value: null, error: null };
}

/** Os ficheiros de um projecto, só para ler: as alterações, ou tudo o que está no git. */
export function FilesView({ team, project, copies, initialCopy }: { team: Team; project: Project; copies: Session[]; initialCopy: string }) {
  const [wantedCopy, setCopy] = useState(initialCopy);
  const [view, setView] = useState<View>('changes');
  const [path, setPath] = useState<string | null>(null);
  const [version, setVersion] = useState(0);
  // A cópia pode ter sido apagada entretanto.
  const copy = copies.find((s) => s.id === wantedCopy)?.id ?? '';
  const place = { team: team.id, project: project.id, copy: copy || undefined };
  const key = `${copy}|${version}`;
  const views = [['changes', tr('Changes', 'Alterações')], ['all', tr('All files', 'Todos os ficheiros')]] as const;
  if (!team.online) return null;
  return (
    <>
      <div className="file-bar">
        {copies.length > 0 && (
          <Field label={tr('Where', 'Onde')}>
            <select value={copy} onChange={(e) => { setCopy(e.target.value); setPath(null); }}>
              <option value="">{tr('Main repository', 'Repositório principal')}</option>
              {copies.map((s) => <option key={s.id} value={s.id}>{s.copy!.branch}</option>)}
            </select>
          </Field>
        )}
        <div className="segments" role="group" aria-label={tr('What to show', 'O que mostrar')}>
          {views.map(([value, label]) => <button key={value} aria-pressed={view === value} onClick={() => { setView(value); setPath(null); }}>{label}</button>)}
        </div>
        <button onClick={() => setVersion(version + 1)}>{tr('Refresh', 'Actualizar')}</button>
      </div>
      <div className={`files ${path ? 'open' : ''}`}>
        <div className="tree">
          {view === 'changes'
            ? <Changes id={key} load={() => api.changes(place)} selected={path} onSelect={setPath} />
            : <Folder key={copy} id={key} folder="" load={(folder) => api.folder(place, folder)} selected={path} onSelect={setPath} />}
        </div>
        <div className="viewer">
          {path
            ? <Viewer id={`${key}|${view}|${path}`} path={path} isDiff={view === 'changes'} load={() => (view === 'changes' ? api.fileChanges(place, path) : api.file(place, path))} onClose={() => setPath(null)} />
            : <Empty>{tr('Choose a file.', 'Escolha um ficheiro.')}</Empty>}
        </div>
      </div>
    </>
  );
}

const hiddenText = (n: number) => tr(
  `${n} not shown here: the name suggests passwords or keys.`,
  `${n} não ${n === 1 ? 'aparece' : 'aparecem'} aqui: o nome sugere palavras-passe ou chaves.`);
const moreText = () => tr('There are more than the ones shown.', 'Há mais do que os que aparecem.');

interface Selection { selected: string | null; onSelect: (path: string) => void }

function Changes({ id, load, selected, onSelect }: Selection & { id: string; load: () => Promise<ProjectChanges> }) {
  const { value, error } = useLoaded(id, load);
  if (error) return <ErrorText>{error}</ErrorText>;
  if (!value) return <Empty>{tr('Reading…', 'A ler…')}</Empty>;
  return (
    <>
      <small>{value.base
        ? tr(`Since ${value.base}, including commits not integrated yet.`, `Desde o ${value.base}, incluindo commits por integrar.`)
        : tr('Not committed yet.', 'Ainda por commitar.')}</small>
      {value.files.length === 0 && <Empty>{tr('No changes.', 'Não há alterações.')}</Empty>}
      {value.files.map((f) => (
        <button key={f.path} aria-current={selected === f.path} onClick={() => onSelect(f.path)}>
          <span className="grow">{f.path}</span><Count file={f} />
        </button>
      ))}
      {value.more && <small>{moreText()}</small>}
      {value.hidden > 0 && <small>{hiddenText(value.hidden)}</small>}
    </>
  );
}

function Count({ file }: { file: ChangedFile }) {
  if (file.change === 'Deleted') return <small className="minus">{tr('deleted', 'apagado')}</small>;
  return (
    <small>
      {file.change === 'Added' && <span className="plus">{tr('new', 'novo')} </span>}
      {file.added !== null && file.added > 0 && <span className="plus">+{file.added} </span>}
      {file.removed !== null && file.removed > 0 && <span className="minus">−{file.removed}</span>}
    </small>
  );
}

/** Uma pasta de cada vez, para um projecto grande abrir depressa. */
function Folder({ id, folder, load, ...selection }: Selection & { id: string; folder: string; load: (folder: string) => ReturnType<typeof api.folder> }) {
  const { value, error } = useLoaded(`${id}|${folder}`, () => load(folder));
  const [open, setOpen] = useState<ReadonlySet<string>>(new Set());
  const toggle = (name: string) => setOpen((all) => {
    const next = new Set(all);
    if (!next.delete(name)) next.add(name);
    return next;
  });
  if (error) return <ErrorText>{error}</ErrorText>;
  if (!value) return <Empty>{tr('Reading…', 'A ler…')}</Empty>;
  const pathOf = (name: string) => (folder ? `${folder}/${name}` : name);
  return (
    <>
      {value.entries.length === 0 && <Empty>{tr('Nothing to show.', 'Nada para mostrar.')}</Empty>}
      {value.entries.map((e) => (e.isFolder ? (
        <div key={`${e.name}/`}>
          <button aria-expanded={open.has(e.name)} onClick={() => toggle(e.name)}><span aria-hidden="true">{open.has(e.name) ? '▾' : '▸'}</span><span className="grow">{e.name}</span></button>
          {open.has(e.name) && <div className="branch"><Folder id={id} folder={pathOf(e.name)} load={load} {...selection} /></div>}
        </div>
      ) : (
        <button key={e.name} aria-current={selection.selected === pathOf(e.name)} onClick={() => selection.onSelect(pathOf(e.name))}><span className="grow">{e.name}</span></button>
      )))}
      {value.more && <small>{moreText()}</small>}
      {value.hidden > 0 && <small>{hiddenText(value.hidden)}</small>}
    </>
  );
}

function Viewer({ id, path, isDiff, load, onClose }: { id: string; path: string; isDiff: boolean; load: () => Promise<FileText>; onClose: () => void }) {
  const { value, error } = useLoaded(id, load);
  let body: ReactNode = <Empty>{tr('Reading…', 'A ler…')}</Empty>;
  if (error) body = <ErrorText>{error}</ErrorText>;
  else if (value?.problem === 'Binary') body = <Empty>{tr('This file is not text.', 'Este ficheiro não é texto.')}</Empty>;
  else if (value?.problem === 'TooLarge') body = <Empty>{tr('This file is too large to show here.', 'Este ficheiro é grande de mais para se mostrar aqui.')}</Empty>;
  else if (value && !value.text) body = <Empty>{isDiff ? tr('No lines changed.', 'Não há linhas alteradas.') : tr('This file is empty.', 'Este ficheiro está vazio.')}</Empty>;
  else if (value) body = isDiff ? <Diff text={value.text!} /> : <pre>{value.text}</pre>;
  return (
    <>
      <header><button className="close" onClick={onClose}>{tr('Back', 'Voltar')}</button><code>{path}</code></header>
      {body}
    </>
  );
}

const lineClass = (line: string) => (line.startsWith('+') ? 'added' : line.startsWith('-') ? 'removed' : line.startsWith('@@') ? 'place' : undefined);

function Diff({ text }: { text: string }) {
  return <pre className="diff">{text.replace(/\n$/, '').split('\n').map((line, i) => <span key={i} className={lineClass(line)}>{line || ' '}</span>)}</pre>;
}
