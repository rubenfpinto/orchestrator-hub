import { spawn } from 'node:child_process';
import { ensureDataFiles } from './config.ts';
import { startServer } from './server.ts';

const created = await ensureDataFiles();
if (created.length) console.log(`Criados a partir de examples/: ${created.join(', ')}`);

const { port } = await startServer();
const url = `http://127.0.0.1:${port}/`;
console.log(`Orchestrator a correr em ${url}  (Ctrl+C para parar)`);
console.log('Atenção: ao parar o servidor, os terminais abertos no browser terminam (retomam-se depois). As janelas externas continuam.');

if (process.argv.includes('--open')) {
  spawn('cmd.exe', ['/d', '/c', 'start', '', url], { detached: true, stdio: 'ignore' }).unref();
}
