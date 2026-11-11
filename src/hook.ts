/**
 * Hook do Claude Code: regista o que o agente está a fazer, para o Orchestrator mostrar o estado.
 * Uso (configurado pela app em --settings): node hook.ts <pasta da sessão>
 * Recebe no stdin o JSON do evento e escreve activity.json na pasta da sessão.
 * Nunca falha: um hook com erro não pode atrapalhar o agente.
 */
import { writeFileSync } from 'node:fs';
import path from 'node:path';

const dir = process.argv[2];

function stateFor(event: string, message: string): 'working' | 'needs' | 'idle' | null {
  switch (event) {
    case 'UserPromptSubmit':
    case 'PreToolUse':
    case 'PostToolUse':
      return 'working';
    case 'Stop':
    case 'SessionStart':
      return 'idle';
    case 'Notification':
      // "Claude is waiting for your input" = terminou e está parado; o resto (permissões, perguntas) precisa de mim.
      return /waiting for your input/i.test(message) ? 'idle' : 'needs';
    default:
      return null;
  }
}

let input = '';
const done = () => {
  try {
    const data = JSON.parse(input || '{}') as { hook_event_name?: string; message?: string };
    const event = String(data.hook_event_name ?? '');
    const message = String(data.message ?? '');
    const state = stateFor(event, message);
    if (dir && state) {
      writeFileSync(path.join(dir, 'activity.json'), JSON.stringify({ state, event, message, at: new Date().toISOString() }));
    }
  } catch {
    /* ignorar */
  }
  process.exit(0);
};

process.stdin.setEncoding('utf8');
process.stdin.on('data', (d) => (input += d));
process.stdin.on('end', done);
process.stdin.on('error', done);
setTimeout(done, 3000).unref();
