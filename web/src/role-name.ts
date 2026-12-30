import type { Team } from './api';
import { tr } from './i18n';

const included = (): Record<string, [original: string, name: string]> => ({
  developer: ['Developer', tr('Developer', 'Programador')],
  reviewer: ['Reviewer', tr('Reviewer', 'Revisor')],
  architect: ['Architect', tr('Architect', 'Arquitecto')],
  designer: ['Designer / frontend', 'Designer / frontend'],
  tests: ['Tests', tr('Tests', 'Testes')],
  manager: ['Manager', tr('Manager', 'Gestor')],
  documentation: ['Documentation', tr('Documentation', 'Documentação')],
});

/** O nome de um papel. Os que vêm com o programa são traduzidos, se ninguém lhes mudou o nome. */
export function roleName(team: Team, id: string | null | undefined): string {
  if (!id) return tr('No role', 'Sem papel');
  const name = team.roles.find((r) => r.id === id)?.name ?? id;
  const [original, translated] = included()[id] ?? [];
  return translated && (name === original || name === id) ? translated : name;
}
