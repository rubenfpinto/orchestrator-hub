import path from 'node:path';
import { fileURLToPath } from 'node:url';

/** Pasta do código (src, public, node_modules). */
export const APP_DIR = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');

/** Lançador que corre entre o terminal e o agente (nos dois modos). */
export const LAUNCHER = path.join(APP_DIR, 'src', 'launcher.ts');

/**
 * Pasta dos dados (settings.json, agents.json, global, projects, .state).
 * Por omissão é a própria pasta do Orchestrator; os testes apontam-na para uma pasta temporária.
 */
let root = process.env.ORCH_ROOT ? path.resolve(process.env.ORCH_ROOT) : APP_DIR;

export function setRoot(dir: string): void {
  root = path.resolve(dir);
}

export const paths = {
  root: () => root,
  settings: () => path.join(root, 'settings.json'),
  agents: () => path.join(root, 'agents.json'),
  global: () => path.join(root, 'global'),
  projects: () => path.join(root, 'projects'),
  state: () => path.join(root, '.state'),
  sessions: () => path.join(root, '.state', 'sessions'),
  assignments: () => path.join(root, '.state', 'assignments.json'),
};
