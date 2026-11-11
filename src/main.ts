import { spawn } from 'node:child_process';
import { ensureDataFiles } from './config.ts';
import { tr } from './i18n.ts';
import { startServer } from './server.ts';

const created = await ensureDataFiles();
// O servidor lê o settings.json ao arrancar, e é aí que fica escolhida a língua das mensagens.
const { port } = await startServer();
const url = `http://127.0.0.1:${port}/`;
if (created.length) console.log(tr(`Created from examples/: ${created.join(', ')}`, `Criados a partir de examples/: ${created.join(', ')}`));
console.log(tr(`Orchestrator running at ${url}  (Ctrl+C to stop)`, `Orchestrator a correr em ${url}  (Ctrl+C para parar)`));
console.log(
  tr(
    'Note: stopping the server ends the terminals open in the browser (they can be resumed later). External windows keep running.',
    'Atenção: ao parar o servidor, os terminais abertos no browser terminam (retomam-se depois). As janelas externas continuam.',
  ),
);

if (process.argv.includes('--open')) {
  spawn('cmd.exe', ['/d', '/c', 'start', '', url], { detached: true, stdio: 'ignore' }).unref();
}
