import { useState } from 'react';
import { Board, ProjectTag, type Place } from '../board';
import { tr } from '../i18n';
import { useLive } from '../live';
import { Empty } from '../ui';

/** Ângulo de ouro: projectos seguidos ficam com cores bem diferentes, sejam quantos forem. */
const HUE_STEP = 137.5;
/** Roxo: os primeiros projectos não ficam com o verde e o vermelho dos estados. */
const FIRST_HUE = 285;
const keyOf = ({ team, project }: Place) => `${team.id}/${project.id}`;

/** As tasks de todos os projectos. O estado é o mesmo do quadro de cada projecto. */
export function BoardPage() {
  const teams = useLive().teams!;
  const [filter, setFilter] = useState<string | null>(null);
  const places = teams.flatMap((team) => team.projects.filter((p) => !p.archived).map((project) => ({ team, project })));
  const hues = new Map(places.map(({ project }, i) => [project, Math.round((FIRST_HUE + i * HUE_STEP) % 360)]));
  const chosen = places.filter((p) => keyOf(p) === filter);
  return (
    <>
      <header className="page-head"><h1>{tr('Board', 'Quadro')}</h1></header>
      {places.length === 0 ? <Empty>{tr('No projects yet.', 'Ainda não há projectos.')}</Empty> : (
        <>
          <div className="choices board-filter" role="group" aria-label={tr('Project', 'Projecto')}>
            <button aria-pressed={chosen.length === 0} onClick={() => setFilter(null)}>{tr('All', 'Todos')}</button>
            {places.map((place) => (
              <button key={keyOf(place)} aria-pressed={filter === keyOf(place)} onClick={() => setFilter(keyOf(place))}>
                <ProjectTag name={teams.length > 1 ? `${place.project.name} · ${place.team.name}` : place.project.name} hue={hues.get(place.project)!} />
              </button>
            ))}
          </div>
          <Board places={chosen.length > 0 ? chosen : places} hues={hues} />
        </>
      )}
    </>
  );
}
