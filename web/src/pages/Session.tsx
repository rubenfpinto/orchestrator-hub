import { FitAddon } from '@xterm/addon-fit';
import { Terminal } from '@xterm/xterm';
import { useEffect, useRef, useState, type KeyboardEvent } from 'react';
import { Link, Navigate, useNavigate, useParams } from 'react-router';
import { api, type CommandResult, type TerminalSnapshot } from '../api';
import { errorText, tr } from '../i18n';
import { isRunning, useLive } from '../live';
import { ConfirmButton, Dot, ErrorText, sessionState, useAction } from '../ui';

const ESC = '\x1b';
/** Teclas que um teclado de telemóvel não tem e que os menus dos agentes usam. */
const KEYS: [string, string, string][] = [
  ['Esc', ESC, 'Escape'],
  ['↑', `${ESC}[A`, 'Up'],
  ['↓', `${ESC}[B`, 'Down'],
  ['Tab', '\t', 'Tab'],
  ['⇧Tab', `${ESC}[Z`, 'Shift Tab'],
  ['Ctrl C', '\x03', 'Control C'],
  ['Enter', '\r', 'Enter'],
];
/** O agente precisa de receber o texto colado antes do Enter, senão trata-o como mais uma linha. */
const SUBMIT_DELAY_MS = 80;

export function SessionPage() {
  const { teamId, sessionId } = useParams();
  const { teams } = useLive();
  const navigate = useNavigate();
  const { busy, error, run } = useAction();
  const team = teams!.find((t) => t.id === teamId);
  const session = team?.sessions.find((s) => s.id === sessionId);
  if (!team) return <Navigate to="/" replace />;
  if (!session) {
    // Depois de o Hub reiniciar, as sessões só aparecem quando o PC volta a ligar-se.
    return team.online && team.sessions.length > 0
      ? <Navigate to={`/teams/${team.id}`} replace />
      : <p className="banner">{tr('Waiting for this PC to connect…', 'À espera que este PC se ligue…')}</p>;
  }
  const state = sessionState(session);
  const resume = async () => {
    const next = await api.resume(team.id, session.id);
    await navigate(`/teams/${team.id}/sessions/${next.id}`, { replace: true });
  };
  return (
    <div className="session">
      <header className="page-head">
        <Link className="back" to={`/teams/${team.id}`}>{team.name}</Link>
        <h1 className="ellipsis">{session.title}</h1>
        <span className="tag"><Dot tone={state.tone} /> {state.text}</span>
        <span className="actions">
          {isRunning(session)
            ? <ConfirmButton disabled={busy || !team.online} confirm={tr('Confirm stop', 'Confirmar')} onConfirm={() => run(() => api.stop(team.id, session.id))}>{tr('Stop', 'Parar')}</ConfirmButton>
            : session.canResume && <button disabled={busy || !team.online} onClick={() => run(resume)}>{tr('Resume', 'Retomar')}</button>}
        </span>
      </header>
      <ErrorText>{error}</ErrorText>
      {state.tone === 'needs' && session.activityMessage && <p className="banner needs">{session.activityMessage}</p>}
      <TerminalView key={session.id} teamId={team.id} sessionId={session.id} online={team.online} running={isRunning(session)} />
    </div>
  );
}

function TerminalView({ teamId, sessionId, online, running }: { teamId: string; sessionId: string; online: boolean; running: boolean }) {
  const { connection, connected } = useLive();
  const host = useRef<HTMLDivElement>(null);
  const [terminal, setTerminal] = useState<Terminal | null>(null);
  const [problem, setProblem] = useState<string | null>(null);
  const available = connected && online;
  const send = (data: string) => void connection.invoke('SendInput', teamId, sessionId, data).catch(() => setProblem(errorText('team_offline')));

  useEffect(() => {
    const term = new Terminal({
      fontFamily: '"Cascadia Mono", "JetBrains Mono Variable", Consolas, monospace',
      fontSize: matchMedia('(max-width: 720px)').matches ? 11 : 13,
      scrollback: 10_000,
      theme: { background: '#000000' },
    });
    const fit = new FitAddon();
    term.loadAddon(fit);
    term.open(host.current!);
    fit.fit();
    const observer = new ResizeObserver(() => fit.fit());
    observer.observe(host.current!);
    setTerminal(term);
    return () => {
      observer.disconnect();
      term.dispose();
    };
  }, []);

  useEffect(() => {
    if (!terminal || !available) return;
    let closed = false;
    /** -1 = ainda à espera do retrato inicial; o que chegar entretanto fica guardado. */
    let last = -1;
    let early: [number, string][] = [];

    const open = async () => {
      last = -1;
      early = [];
      try {
        const result = await connection.invoke<CommandResult<TerminalSnapshot>>('OpenTerminal', teamId, sessionId);
        if (closed) return;
        if (!result.value) return setProblem(errorText(result.errorCode ?? ''));
        setProblem(null);
        terminal.reset();
        terminal.write(result.value.data);
        last = result.value.seq;
        for (const [seq, data] of early) receive(seq, data);
        if (result.value.live) resize({ cols: terminal.cols, rows: terminal.rows });
      } catch {
        if (!closed) setProblem(errorText('team_offline'));
      }
    };
    const receive = (seq: number, data: string) => {
      if (last < 0) early.push([seq, data]);
      else if (seq === last + 1) {
        terminal.write(data);
        last = seq;
      } else if (seq > last) void open(); // Perdeu-se alguma coisa pelo caminho: pede tudo de novo.
    };
    const onOutput = (team: string, session: string, seq: number, data: string) => {
      if (team === teamId && session === sessionId) receive(seq, data);
    };
    const resize = ({ cols, rows }: { cols: number; rows: number }) => void connection.invoke('ResizeTerminal', teamId, sessionId, cols, rows).catch(() => {});

    connection.on('TerminalOutput', onOutput);
    const input = terminal.onData(send);
    const resized = terminal.onResize(resize);
    void open();
    return () => {
      closed = true;
      connection.off('TerminalOutput', onOutput);
      input.dispose();
      resized.dispose();
      void connection.invoke('CloseTerminal', teamId, sessionId).catch(() => {});
    };
  }, [terminal, available, connection, teamId, sessionId]);

  return (
    <>
      {!available && <p className="banner">{tr('No connection to this PC. The agent keeps working.', 'Sem ligação a este PC. O agente continua a trabalhar.')}</p>}
      <ErrorText>{available ? problem : null}</ErrorText>
      <div className="terminal" ref={host} />
      {running && <Composer disabled={!available} send={send} />}
    </>
  );
}

function Composer({ disabled, send }: { disabled: boolean; send: (data: string) => void }) {
  const [text, setText] = useState('');
  const submit = () => {
    if (!text.trim() || disabled) return;
    // Colagem delimitada: as quebras de linha ficam na mensagem em vez de a enviarem a meio.
    send(text.includes('\n') ? `${ESC}[200~${text}${ESC}[201~` : text);
    setTimeout(() => send('\r'), SUBMIT_DELAY_MS);
    setText('');
  };
  const onKeyDown = (e: KeyboardEvent) => {
    if (e.key === 'Enter' && !e.shiftKey && !e.nativeEvent.isComposing) {
      e.preventDefault();
      submit();
    }
  };
  return (
    <div className="composer">
      <div className="keys">
        {KEYS.map(([label, data, name]) => <button key={name} aria-label={name} disabled={disabled} onClick={() => send(data)}>{label}</button>)}
      </div>
      <div className="inline">
        <textarea rows={1} value={text} onChange={(e) => setText(e.target.value)} onKeyDown={onKeyDown}
          placeholder={tr('Message to the agent', 'Mensagem para o agente')} aria-label={tr('Message to the agent', 'Mensagem para o agente')} />
        <button className="primary" disabled={disabled || !text.trim()} onClick={submit}>{tr('Send', 'Enviar')}</button>
      </div>
    </div>
  );
}
