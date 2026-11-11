/**
 * Corre dentro do terminal (pseudo-terminal do browser ou janela de consola) e lança o agente.
 * Uso: node src/launcher.ts <pasta da sessão>
 *
 * Lê spec.json da pasta da sessão, limpa e completa o ambiente, lança o agente com o terminal
 * herdado e no fim escreve exit.json. Assim os dois modos lançam o agente exactamente da mesma forma.
 */
import { spawn } from 'node:child_process';
import { readFileSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { isLanguage, setLanguage, tr } from './i18n.ts';

interface LaunchSpec {
  title: string;
  mode: 'browser' | 'external';
  file: string;
  args: string[];
  verbatim: boolean;
  cwd: string;
  env: Record<string, string>;
  envRemove: string[];
  language?: string;
}

const dir = process.argv[2];
if (!dir) {
  console.error('Usage: node launcher.ts <session folder>');
  process.exit(2);
}

const spec = JSON.parse(readFileSync(path.join(dir, 'spec.json'), 'utf8')) as LaunchSpec;
if (isLanguage(spec.language)) setLanguage(spec.language);
const started = Date.now();

function writeExit(data: Record<string, unknown>): void {
  try {
    writeFileSync(path.join(dir, 'exit.json'), JSON.stringify({ ...data, endedAt: new Date().toISOString() }, null, 2));
  } catch {
    /* sem pasta não há nada a fazer */
  }
}

function finish(code: number): void {
  // Na janela externa, se o agente falhar, a janela fica aberta para se ler o erro.
  if (spec.mode === 'external' && code !== 0) {
    const text = tr(`The agent exited with code ${code}. Press Enter to close.`, `O agente terminou com o código ${code}. Carrega Enter para fechar.`);
    process.stdout.write(`\r\n\x1b[33m[Orchestrator] ${text}\x1b[0m\r\n`);
    process.stdin.resume();
    process.stdin.once('data', () => process.exit(code));
    return;
  }
  process.exit(code);
}

const env: NodeJS.ProcessEnv = { ...process.env };
const remove = new Set(spec.envRemove.map((k) => k.toLowerCase()));
for (const k of Object.keys(env)) if (remove.has(k.toLowerCase())) delete env[k];
Object.assign(env, spec.env);

writeFileSync(path.join(dir, 'launcher.json'), JSON.stringify({ pid: process.pid, startedAt: new Date(started).toISOString() }, null, 2));
process.stdout.write(`\x1b]0;${spec.title.replace(/[\x00-\x1f]/g, ' ')}\x07`);

// O Ctrl+C chega aos dois processos; quem decide o que fazer é o agente.
process.on('SIGINT', () => {});
process.on('SIGBREAK', () => {});

const child = spawn(spec.file, spec.args, {
  cwd: spec.cwd,
  env,
  stdio: 'inherit',
  windowsVerbatimArguments: spec.verbatim,
});

let done = false;
child.on('error', (err) => {
  if (done) return;
  done = true;
  const text = tr(`Could not start ${spec.file}: ${err.message}`, `Não consegui lançar ${spec.file}: ${err.message}`);
  process.stdout.write(`\r\n\x1b[31m[Orchestrator] ${text}\x1b[0m\r\n`);
  writeExit({ exitCode: -1, error: err.message });
  finish(1);
});

child.on('exit', (code, signal) => {
  if (done) return;
  done = true;
  const exitCode = code ?? (signal ? 1 : 0);
  writeExit({ exitCode, signal, seconds: Math.round((Date.now() - started) / 1000) });
  finish(exitCode);
});
