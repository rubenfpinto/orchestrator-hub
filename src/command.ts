import { existsSync, readFileSync } from 'node:fs';
import path from 'node:path';
import { HttpError } from './config.ts';
import { tr } from './i18n.ts';

/**
 * Preenche os grupos de argumentos do agents.json. Um grupo só entra se todos os seus
 * marcadores {x} tiverem valor; assim ["--model", "{model}"] desaparece quando não se escolhe modelo.
 */
export function fillTemplate(groups: string[][], vars: Record<string, string | undefined | null>): string[] {
  const out: string[] = [];
  for (const group of groups) {
    let complete = true;
    const filled = group.map((arg) =>
      arg.replace(/\{(\w+)\}/g, (_m, key: string) => {
        const v = vars[key];
        if (v === undefined || v === null || v === '') {
          complete = false;
          return '';
        }
        return v;
      }),
    );
    if (complete) out.push(...filled);
  }
  return out;
}

export interface Resolved {
  /** Caminho encontrado no PATH. */
  path: string;
  /** O que se lança de facto (o próprio .exe, ou o node para os .cmd do npm). */
  file: string;
  prefixArgs: string[];
  /** true = .cmd/.bat que não se conseguiu desmontar; corre pelo cmd.exe, com limitações. */
  viaCmd: boolean;
}

function envValue(env: NodeJS.ProcessEnv, name: string): string {
  const key = Object.keys(env).find((k) => k.toLowerCase() === name.toLowerCase());
  return key ? (env[key] ?? '') : '';
}

/** Os .cmd que o npm cria só chamam o node com um .js; lançar esse .js directamente evita as regras de aspas do cmd.exe. */
export function parseNpmShim(shimPath: string): string | null {
  let text: string;
  try {
    text = readFileSync(shimPath, 'utf8');
  } catch {
    return null;
  }
  const m = /"%(?:~)?dp0%?\\?([^"%]+?\.[cm]?js)"/i.exec(text);
  if (!m) return null;
  const js = path.join(path.dirname(shimPath), m[1]);
  return existsSync(js) ? js : null;
}

export function resolveExecutable(command: string, env: NodeJS.ProcessEnv = process.env): Resolved | null {
  const exts = (envValue(env, 'PATHEXT') || '.COM;.EXE;.BAT;.CMD').split(';').filter(Boolean);
  const candidates: string[] = [];
  const hasDir = command.includes('/') || command.includes('\\');
  const dirs = hasDir ? [''] : envValue(env, 'PATH').split(path.delimiter).filter(Boolean);
  for (const dir of dirs) {
    const base = dir ? path.join(dir, command) : command;
    if (path.extname(base)) candidates.push(base);
    for (const ext of exts) candidates.push(base + ext.toLowerCase());
  }
  for (const c of candidates) {
    if (!existsSync(c)) continue;
    const ext = path.extname(c).toLowerCase();
    if (ext === '.cmd' || ext === '.bat') {
      const js = parseNpmShim(c);
      if (js) return { path: c, file: process.execPath, prefixArgs: [js], viaCmd: false };
      return { path: c, file: 'cmd.exe', prefixArgs: [], viaCmd: true };
    }
    if (ext === '.exe' || ext === '.com') return { path: c, file: c, prefixArgs: [], viaCmd: false };
  }
  return null;
}

export interface SpawnSpec {
  file: string;
  args: string[];
  /** Linha de comandos já montada à mão (só para o cmd.exe). */
  verbatim: boolean;
}

function quoteArg(a: string): string {
  return /[\s"]/.test(a) || a === '' ? `"${a.replace(/(\\*)"/g, '$1$1\\"').replace(/(\\+)$/, '$1$1')}"` : a;
}

export function buildSpawn(resolved: Resolved, args: string[]): SpawnSpec {
  if (!resolved.viaCmd) return { file: resolved.file, args: [...resolved.prefixArgs, ...args], verbatim: false };
  for (const a of args) {
    if (/["%\r\n]/.test(a)) {
      throw new HttpError(
        400,
        tr(
          `${path.basename(resolved.path)} is a .cmd file and does not accept arguments with quotes, % or several lines. Set the agent instructions to "firstMessage" mode.`,
          `${path.basename(resolved.path)} é um .cmd e não aceita argumentos com aspas, % ou várias linhas. Ponha as instruções do agente em modo "firstMessage".`,
        ),
      );
    }
  }
  const line = [resolved.path, ...args].map((a) => `"${a}"`).join(' ');
  return { file: 'cmd.exe', args: ['/d', '/s', '/c', `"${line}"`], verbatim: true };
}

/** Tamanho aproximado da linha de comandos final (o limite do Windows é 32 767). */
export function commandLineLength(spec: SpawnSpec): number {
  return [spec.file, ...spec.args].reduce((n, a) => n + quoteArg(a).length + 1, 0);
}

export const COMMAND_LINE_LIMIT = 30000;

/** Comando legível para a pré-visualização; os argumentos longos aparecem resumidos. */
export function previewCommand(spec: SpawnSpec): string {
  return [spec.file, ...spec.args]
    .map((a) => (a.length > 300 ? `<${a.length} caracteres>` : quoteArg(a)))
    .join(' ');
}
