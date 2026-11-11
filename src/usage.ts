import { open, readdir, stat } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';

/**
 * Tokens de uma conversa do Claude Code, lidos dos ficheiros que ele próprio grava em
 * <pasta de config>/projects/<pasta do projecto>/<id da sessão>.jsonl (e subagents/*.jsonl).
 */
export interface Usage {
  /** Entrada nova (não vinha da cache). */
  input: number;
  /** Entrada escrita na cache (paga-se como entrada nova, um pouco mais cara). */
  cacheWrite: number;
  /** Entrada lida da cache (muito mais barata). */
  cacheRead: number;
  output: number;
  /** Respostas do modelo. */
  messages: number;
  /** Tamanho do contexto na última resposta da conversa principal. */
  context: number;
  model: string | null;
}

interface MsgUsage {
  input: number;
  cacheWrite: number;
  cacheRead: number;
  output: number;
}

interface FileState {
  offset: number;
  rest: string;
  msgs: Map<string, MsgUsage>;
  lastContext: number;
  model: string | null;
}

const files = new Map<string, FileState>();
/** Uma leitura de cada vez por ficheiro (o resto da última linha incompleta passa de uma leitura para a seguinte). */
const locks = new Map<string, Promise<unknown>>();

function readFileUsage(file: string): Promise<FileState | null> {
  const prev = locks.get(file) ?? Promise.resolve();
  const next = prev.then(() => readFileUsageNow(file));
  const settled = next.catch(() => null);
  locks.set(file, settled);
  void settled.then(() => {
    if (locks.get(file) === settled) locks.delete(file);
  });
  return next;
}

/** Pasta de conversas do Claude Code para um projecto: o caminho com tudo o que não é letra ou dígito trocado por "-". */
export function claudeTranscriptDir(configDir: string | null, cwd: string): string {
  const base = configDir ?? process.env.CLAUDE_CONFIG_DIR ?? path.join(os.homedir(), '.claude');
  return path.join(base, 'projects', cwd.replace(/[^A-Za-z0-9]/g, '-'));
}

const num = (v: unknown): number => (typeof v === 'number' && Number.isFinite(v) ? v : 0);

/** Lê só o que o ficheiro cresceu desde a última vez. A mesma resposta aparece em várias linhas: conta a última. */
async function readFileUsageNow(file: string): Promise<FileState | null> {
  let size: number;
  try {
    size = (await stat(file)).size;
  } catch {
    return null;
  }
  let st = files.get(file);
  if (!st || size < st.offset) {
    st = { offset: 0, rest: '', msgs: new Map(), lastContext: 0, model: null };
    files.set(file, st);
  }
  if (size === st.offset) return st;
  const fh = await open(file, 'r');
  try {
    const buf = Buffer.alloc(size - st.offset);
    await fh.read(buf, 0, buf.length, st.offset);
    st.offset = size;
    const lines = (st.rest + buf.toString('utf8')).split('\n');
    st.rest = lines.pop() ?? '';
    for (const line of lines) {
      if (!line.includes('"usage"')) continue;
      let o: any;
      try {
        o = JSON.parse(line);
      } catch {
        continue;
      }
      const m = o?.type === 'assistant' ? o.message : null;
      const u = m?.usage;
      if (!u || typeof m.id !== 'string') continue;
      const mu: MsgUsage = {
        input: num(u.input_tokens),
        cacheWrite: num(u.cache_creation_input_tokens),
        cacheRead: num(u.cache_read_input_tokens),
        output: num(u.output_tokens),
      };
      st.msgs.set(m.id, mu);
      st.lastContext = mu.input + mu.cacheWrite + mu.cacheRead + mu.output;
      if (typeof m.model === 'string' && !m.model.startsWith('<')) st.model = m.model;
    }
  } finally {
    await fh.close();
  }
  return st;
}

export async function claudeSessionUsage(configDir: string | null, cwd: string, sessionId: string): Promise<Usage | null> {
  const dir = claudeTranscriptDir(configDir, cwd);
  const main = await readFileUsage(path.join(dir, `${sessionId}.jsonl`));
  if (!main) return null;
  const parts: FileState[] = [main];
  try {
    const subDir = path.join(dir, sessionId, 'subagents');
    for (const f of await readdir(subDir)) {
      if (!f.endsWith('.jsonl')) continue;
      const s = await readFileUsage(path.join(subDir, f));
      if (s) parts.push(s);
    }
  } catch {
    /* sem subagentes */
  }
  const total: Usage = { input: 0, cacheWrite: 0, cacheRead: 0, output: 0, messages: 0, context: main.lastContext, model: main.model };
  for (const p of parts) {
    for (const u of p.msgs.values()) {
      total.input += u.input;
      total.cacheWrite += u.cacheWrite;
      total.cacheRead += u.cacheRead;
      total.output += u.output;
      total.messages++;
    }
  }
  return total;
}
