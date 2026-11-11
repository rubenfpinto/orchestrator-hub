import { test } from 'node:test';
import assert from 'node:assert/strict';
import { mkdtempSync, writeFileSync, mkdirSync, readFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { parseFrontmatter, isTaskFileName } from '../src/tasks.ts';
import { buildSpawn, fillTemplate, parseNpmShim, resolveExecutable } from '../src/command.ts';
import { buildFirstMessage } from '../src/prompt.ts';
import { ensureDataFiles, isSafeName } from '../src/config.ts';
import { setRoot } from '../src/paths.ts';
import { claudeSessionUsage, claudeTranscriptDir } from '../src/usage.ts';

test('dados locais: criados a partir de examples/ quando faltam, sem tocar nos que existem', async () => {
  const root = mkdtempSync(path.join(tmpdir(), 'orch-data-'));
  setRoot(root);
  writeFileSync(path.join(root, 'settings.json'), '{"port": 1}');
  assert.deepEqual(await ensureDataFiles(), ['agents.json', 'global', 'projects']);
  assert.equal(readFileSync(path.join(root, 'settings.json'), 'utf8'), '{"port": 1}', 'o que já existe não muda');
  assert.ok(JSON.parse(readFileSync(path.join(root, 'agents.json'), 'utf8')).agents.claude);
  assert.match(readFileSync(path.join(root, 'global', 'modes', 'task-template.md'), 'utf8'), /Task template/);
  assert.deepEqual(await ensureDataFiles(), [], 'à segunda vez não cria nada');
});

test('frontmatter: lê chave: valor, tira comentários e aspas', () => {
  const { meta, body } = parseFrontmatter('\uFEFF---\r\nid: 012\r\ntitle: "Autenticação # Shibboleth"\r\nstatus: pronta            # por-detalhar | pronta\r\n---\r\n\r\n## Objectivo\r\n');
  assert.equal(meta.id, '012');
  assert.equal(meta.title, 'Autenticação # Shibboleth');
  assert.equal(meta.status, 'pronta');
  assert.match(body, /^\r\n## Objectivo/);
});

test('frontmatter: ficheiro sem bloco fica todo no corpo', () => {
  const { meta, body } = parseFrontmatter('# Ideia\n- fazer x');
  assert.deepEqual(meta, {});
  assert.equal(body, '# Ideia\n- fazer x');
});

test('nomes de task e de projecto: recusa caminhos', () => {
  assert.ok(isTaskFileName('001-git.md'));
  assert.ok(!isTaskFileName('../CONTEXT.md'));
  assert.ok(!isTaskFileName('a\\b.md'));
  assert.ok(!isTaskFileName('notas.txt'));
  assert.ok(isSafeName('My project'));
  assert.ok(!isSafeName('..'));
  assert.ok(!isSafeName('a/b'));
  assert.ok(!isSafeName('a&b'));
});

test('fillTemplate: grupos sem valor desaparecem', () => {
  const args = fillTemplate(
    [['--model', '{model}'], ['--effort', '{effort}'], ['-c', 'x={effort}'], ['{firstMessage}'], ['--fixo']],
    { model: 'opus', effort: '', firstMessage: 'olá "mundo"' },
  );
  assert.deepEqual(args, ['--model', 'opus', 'olá "mundo"', '--fixo']);
});

test('shim do npm: lança o .js com o node em vez do .cmd', () => {
  const dir = mkdtempSync(path.join(tmpdir(), 'orch-shim-'));
  mkdirSync(path.join(dir, 'node_modules', 'pkg', 'bin'), { recursive: true });
  writeFileSync(path.join(dir, 'node_modules', 'pkg', 'bin', 'cli.js'), '');
  writeFileSync(path.join(dir, 'fake.cmd'), '@ECHO off\r\n"%_prog%"  "%dp0%\\node_modules\\pkg\\bin\\cli.js" %*\r\n');
  assert.equal(parseNpmShim(path.join(dir, 'fake.cmd')), path.join(dir, 'node_modules', 'pkg', 'bin', 'cli.js'));
  const r = resolveExecutable('fake', { PATH: dir, PATHEXT: '.EXE;.CMD' });
  assert.ok(r);
  assert.equal(r.file, process.execPath);
  assert.equal(r.viaCmd, false);
  assert.deepEqual(buildSpawn(r, ['a b']).args, [r.prefixArgs[0], 'a b']);
});

test('.cmd desconhecido: corre pelo cmd.exe mas recusa argumentos perigosos', () => {
  const dir = mkdtempSync(path.join(tmpdir(), 'orch-cmd-'));
  writeFileSync(path.join(dir, 'outro.cmd'), '@echo %*\r\n');
  const r = resolveExecutable('outro', { PATH: dir, PATHEXT: '.CMD' });
  assert.ok(r?.viaCmd);
  assert.equal(buildSpawn(r, ['ok']).file, 'cmd.exe');
  assert.throws(() => buildSpawn(r, ['linha1\nlinha2']));
  assert.throws(() => buildSpawn(r, ['100%']));
});

test('resolveExecutable: comando inexistente dá null', () => {
  assert.equal(resolveExecutable('nao-existe-de-certeza', { PATH: tmpdir(), PATHEXT: '.EXE' }), null);
});

test('primeira mensagem: uma linha, manda ler CONTEXT.md e a task', () => {
  const m = buildFirstMessage({ kind: 'task', taskFile: '001-x.md', taskTitle: '001 Fazer\nx', hasContext: true });
  assert.ok(!m.includes('\n'));
  assert.match(m, /CONTEXT\.md/);
  assert.match(m, /tasks\/001-x\.md/);
  const f = buildFirstMessage({ kind: 'free', hasContext: false, instructionsFile: 'C:\\s\\instrucoes.md' });
  assert.match(f, /^First, read the file C:\\s\\instrucoes\.md/);
  assert.match(f, /has no CONTEXT\.md yet/);
});

test('tokens: lê a conversa do Claude Code, conta cada resposta uma vez e soma os subagentes', async () => {
  const cfg = mkdtempSync(path.join(tmpdir(), 'orch-usage-'));
  const cwd = path.join('C:', 'Dev', 'My project');
  const dir = claudeTranscriptDir(cfg, cwd);
  assert.equal(path.basename(dir), 'C--Dev-My-project');
  const sid = '11111111-2222-3333-4444-555555555555';
  mkdirSync(path.join(dir, sid, 'subagents'), { recursive: true });
  const msg = (id: string, input: number, cw: number, cr: number, out: number) =>
    JSON.stringify({ type: 'assistant', message: { id, model: 'claude-opus-5-5', usage: { input_tokens: input, cache_creation_input_tokens: cw, cache_read_input_tokens: cr, output_tokens: out } } });
  const file = path.join(dir, `${sid}.jsonl`);
  // a mesma resposta em duas linhas (blocos), e uma linha incompleta no fim
  writeFileSync(file, [JSON.stringify({ type: 'user' }), msg('m1', 10, 100, 0, 5), msg('m1', 10, 100, 0, 7), msg('m2', 2, 50, 110, 20), ''].join('\n') + msg('m3', 1, 0, 0, 1).slice(0, 20));
  writeFileSync(path.join(dir, sid, 'subagents', 'agent-x.jsonl'), msg('s1', 3, 30, 0, 4) + '\n');

  let u = await claudeSessionUsage(cfg, cwd, sid);
  assert.ok(u);
  assert.deepEqual({ ...u }, { input: 15, cacheWrite: 180, cacheRead: 110, output: 31, messages: 3, context: 182, model: 'claude-opus-5-5' });

  // o ficheiro cresce: só se lê o que é novo, e a linha que estava incompleta passa a contar
  writeFileSync(file, readFileSync(file, 'utf8') + msg('m3', 1, 0, 0, 1).slice(20) + '\n');
  u = await claudeSessionUsage(cfg, cwd, sid);
  assert.equal(u!.messages, 4);
  assert.equal(u!.output, 32);
  assert.equal(await claudeSessionUsage(cfg, cwd, 'nao-existe'), null);
});
