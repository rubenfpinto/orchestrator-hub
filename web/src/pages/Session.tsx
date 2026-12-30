import { FitAddon } from '@xterm/addon-fit';
import { Terminal } from '@xterm/xterm';
import { useEffect, useRef, useState } from 'react';
import { Link, Navigate, useNavigate, useParams } from 'react-router';
import { api, type CommandResult, type TerminalSnapshot } from '../api';
import { errorText, tr } from '../i18n';
import { isQueued, isRunning, useLive } from '../live';
import { ChatView, submitMessage } from '../chat';
import { Composer } from '../composer';
import { CopyPanel } from '../copy';
import { ManagerButton, PlanView } from '../manager';
import { QueueActions } from '../queue';
import { roleName } from '../role-name';
import { ConfirmButton, Dot, Empty, ErrorText, sessionState, sessionTitle, useAction } from '../ui';
import { SessionUsage } from '../usage';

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

export function SessionPage() {
  const { teamId, sessionId } = useParams();
  const { teams, connection, connected } = useLive();
  /** A sessão que se está a ver no terminal em vez da conversa. */
  const [terminalOf, setTerminalOf] = useState<string | null>(null);
  const [problem, setProblem] = useState<string | null>(null);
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
  const showChat = session.hasChat && terminalOf !== session.id;
  const available = connected && team.online;
  const queued = isQueued(session);
  const project = session.kind === 'Manager' ? team.projects.find((p) => p.id === session.projectId) : undefined;
  const send = (data: string) =>
    void connection.invoke('SendInput', team.id, session.id, data).then(() => setProblem(null), () => setProblem(errorText('team_offline')));
  const resume = async () => {
    const next = await api.resume(team.id, session.id);
    await navigate(`/teams/${team.id}/sessions/${next.id}`, { replace: true });
  };
  return (
    <div className="session">
      <header className="page-head">
        <Link className="back" to={`/teams/${team.id}`}>{team.name}</Link>
        <h1 className="ellipsis">{sessionTitle(session)}</h1>
        <span className="tag"><Dot tone={state.tone} /> {state.text}</span>
        {session.role && !project && <span className="tag">{roleName(team, session.role)}</span>}
        {session.usage && <SessionUsage usage={session.usage} />}
        <span className="actions">
          {session.hasChat && <button onClick={() => setTerminalOf(showChat ? session.id : null)}>{showChat ? 'Terminal' : tr('Chat', 'Conversa')}</button>}
          {queued && <QueueActions team={team} session={session} />}
          {isRunning(session)
            ? <ConfirmButton disabled={busy || !team.online} confirm={tr('Confirm stop', 'Confirmar')} onConfirm={() => run(() => api.stop(team.id, session.id))}>{tr('Stop', 'Parar')}</ConfirmButton>
            : !queued && session.canResume && <button disabled={busy || !team.online} onClick={() => run(resume)}>{tr('Resume', 'Retomar')}</button>}
          {project && !isRunning(session) && <ManagerButton team={team} project={project} fresh />}
        </span>
      </header>
      <ErrorText>{error ?? problem}</ErrorText>
      {!showChat && state.tone === 'needs' && session.activityMessage && <p className="banner needs">{session.activityMessage}</p>}
      {session.copy && <CopyPanel key={`copy-${session.id}`} team={team} session={session} copy={session.copy} />}
      {session.status === 'Failed' && session.error && <ErrorText>{errorText(session.error)}</ErrorText>}
      {project && <PlanView team={team} project={project} />}
      {queued ? <Empty>{tr('The agent starts by itself when there is a place. The isolated copy, if any, is made at that moment.', 'O agente arranca sozinho quando houver lugar. A cópia isolada, se houver, só é criada nessa altura.')}</Empty> : showChat
        ? <ChatView key={session.id} team={team} session={session} available={available} send={send} openTerminal={() => setTerminalOf(session.id)} />
        : <TerminalView key={session.id} teamId={team.id} sessionId={session.id} available={available} running={isRunning(session)} send={send} />}
    </div>
  );
}

function TerminalView({ teamId, sessionId, available, running, send }: { teamId: string; sessionId: string; available: boolean; running: boolean; send: (data: string) => void }) {
  const { connection } = useLive();
  const latestSend = useRef(send);
  useEffect(() => { latestSend.current = send; });
  const host = useRef<HTMLDivElement>(null);
  const [terminal, setTerminal] = useState<Terminal | null>(null);
  const [problem, setProblem] = useState<string | null>(null);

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
    const input = terminal.onData((data) => latestSend.current(data));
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
      {running && (
        <Composer disabled={!available} onSubmit={(text) => submitMessage(send, text)}>
          <div className="keys">
            {KEYS.map(([label, data, name]) => <button key={name} aria-label={name} disabled={!available} onClick={() => send(data)}>{label}</button>)}
          </div>
        </Composer>
      )}
    </>
  );
}
