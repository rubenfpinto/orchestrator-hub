import { useCallback, useEffect, useLayoutEffect, useRef, useState } from 'react';
import { api, type AgentRequest, type ChatItem, type ChatPage, type ChatToolResult, type RequestAnswer, type Session, type Team } from './api';
import { Composer } from './composer';
import { tr } from './i18n';
import { isRunning } from './live';
import { Empty, ErrorText, Field, Form, Markdown, useAction } from './ui';

const POLL_MS = 1500;
/** A esta distância do fim, a conversa acompanha o que vai chegando. */
const FOLLOW_PX = 80;
/** Começa assim o que o runner escreve ao gestor sobre o andamento do plano (NoticePrefix no SessionManager). */
const NOTICE = '[Orchestrator] ';

interface Conversation { items: ChatItem[]; results: Map<string, ChatToolResult>; start: number; end: number; hasEarlier: boolean }

const collect = (results: ChatToolResult[], into = new Map<string, ChatToolResult>()) => {
  for (const r of results) into.set(r.toolId, r);
  return into;
};
const begin = (page: ChatPage): Conversation => ({ items: page.items, results: collect(page.results), start: page.start, end: page.end, hasEarlier: page.hasEarlier });

/** Segue a conversa: a última página e depois só o que é novo. */
function useConversation(teamId: string, session: Session, available: boolean) {
  const [conversation, setConversation] = useState<Conversation | null>(null);
  const [problem, setProblem] = useState<string | null>(null);
  const end = useRef<number | null>(null);
  const running = isRunning(session);

  useEffect(() => {
    if (!available) return;
    let stopped = false;
    let timer = 0;
    const next = async () => {
      if (!document.hidden) {
        try {
          const page = await api.chat(teamId, session.id, end.current === null ? {} : { after: end.current });
          if (stopped) return;
          setProblem(null);
          if (end.current === null || page.restarted) setConversation(begin(page));
          else if (page.end > end.current)
            setConversation((c) => c && { ...c, items: [...c.items, ...page.items], results: collect(page.results, new Map(c.results)), end: page.end });
          end.current = page.end;
        } catch (e) {
          if (!stopped) setProblem((e as Error).message);
        }
      }
      if (!stopped && running) timer = window.setTimeout(next, POLL_MS);
    };
    const onVisible = () => {
      if (document.hidden) return;
      clearTimeout(timer);
      void next();
    };
    void next();
    document.addEventListener('visibilitychange', onVisible);
    return () => {
      stopped = true;
      clearTimeout(timer);
      document.removeEventListener('visibilitychange', onVisible);
    };
  }, [teamId, session.id, available, running]);

  const loadEarlier = useCallback(async () => {
    if (!conversation) return;
    const page = await api.chat(teamId, session.id, { before: conversation.start });
    // Os resultados das ferramentas desta página podem já ter chegado com a seguinte.
    setConversation((c) => c && { ...c, items: [...page.items, ...c.items], results: collect([...c.results.values()], collect(page.results)), start: page.start, hasEarlier: page.hasEarlier });
  }, [conversation, teamId, session.id]);

  return { conversation, problem, loadEarlier };
}

export function ChatView({ team, session, available, send, openTerminal }: { team: Team; session: Session; available: boolean; send: (data: string) => void; openTerminal: () => void }) {
  const { conversation, problem, loadEarlier } = useConversation(team.id, session, available);
  /** Mensagens enviadas que o agente ainda não leu: enquanto trabalha, ficam à espera. */
  const [sent, setSent] = useState<{ text: string; after: number }[]>([]);
  const { busy, error, run } = useAction();
  const log = useRef<HTMLDivElement>(null);
  const follow = useRef(true);
  const heightBefore = useRef<number | null>(null);
  const { requestId } = session;
  const answer = (id: string, body: RequestAnswer) => run(() => api.answerRequest(team.id, session.id, id, body));
  const waiting = sent.filter((m) => !conversation?.items.some((i) => i.role === 'User' && i.id > m.after && i.text === m.text));
  const needsTerminal = isRunning(session) && session.activity === 'NeedsAttention' && !requestId;

  // O pedido e a caixa de mensagem mudam a altura da conversa: quem estava no fim continua no fim.
  useEffect(() => {
    const box = log.current!;
    const observer = new ResizeObserver(() => { if (follow.current) box.scrollTop = box.scrollHeight; });
    observer.observe(box);
    return () => observer.disconnect();
  }, []);

  useLayoutEffect(() => {
    const box = log.current;
    if (!box) return;
    // Ao carregar mensagens anteriores, o que se estava a ler fica no mesmo sítio.
    if (heightBefore.current !== null) box.scrollTop += box.scrollHeight - heightBefore.current;
    else if (follow.current) box.scrollTop = box.scrollHeight;
    heightBefore.current = null;
  }, [conversation, waiting.length, requestId]);

  const submit = (text: string) => {
    follow.current = true;
    const message = text.trim();
    setSent((all) => [...all, { text: message, after: conversation?.items.at(-1)?.id ?? -1 }]);
    if (requestId) return answer(requestId, { choice: 'Refuse', message });
    submitMessage(send, message);
  };

  return (
    <>
      {!available && <p className="banner">{tr('No connection to this PC. The agent keeps working.', 'Sem ligação a este PC. O agente continua a trabalhar.')}</p>}
      <div className="chat" ref={log} onScroll={(e) => { const b = e.currentTarget; follow.current = b.scrollHeight - b.scrollTop - b.clientHeight < FOLLOW_PX; }}>
        {conversation?.hasEarlier && (
          <button disabled={busy} onClick={() => { heightBefore.current = log.current?.scrollHeight ?? null; void run(loadEarlier); }}>{tr('Earlier messages', 'Mensagens anteriores')}</button>
        )}
        {conversation && conversation.items.length === 0 && waiting.length === 0 && <Empty>{session.kind === 'Manager'
          ? tr('Tell the manager what you want. It proposes a plan before starting any agent.', 'Diga ao gestor o que quer fazer. Ele propõe um plano antes de lançar agentes.')
          : tr('The conversation has not started yet.', 'A conversa ainda não começou.')}</Empty>}
        {conversation && groups(conversation.items).map((group) => <Group key={group[0]?.id} group={group} results={conversation.results} />)}
        {isRunning(session) && waiting.map((m, i) => (
          <div className="me" key={i}><p>{m.text}</p><small>{tr('Sent. The agent has not read it yet.', 'Enviada. O agente ainda não a leu.')}</small></div>
        ))}
      </div>
      <ErrorText>{available ? error ?? problem : null}</ErrorText>
      {requestId && <Request key={requestId} teamId={team.id} session={session} requestId={requestId} busy={busy || !available} answer={(body) => void answer(requestId, body)} openTerminal={openTerminal} />}
      {needsTerminal && (
        <div className="banner needs request">
          <p>{session.activityMessage}</p>
          <p className="muted">{tr('This can only be answered in the terminal. Check which option is selected before pressing Enter.', 'Isto só se responde no terminal. Veja que opção está escolhida antes de carregar em Enter.')}</p>
          <button onClick={openTerminal}>{tr('Open terminal', 'Abrir terminal')}</button>
        </div>
      )}
      {isRunning(session) && <Composer disabled={!available || busy || needsTerminal} onSubmit={submit}
        placeholder={requestId ? tr('Or ask for something else', 'Ou peça outra coisa') : undefined} />}
    </>
  );
}

const ESC = '\x1b';
/** O agente precisa de receber o texto colado antes do Enter, senão trata-o como mais uma linha. */
const SUBMIT_DELAY_MS = 80;

export function submitMessage(send: (data: string) => void, text: string) {
  // Colagem delimitada: as quebras de linha ficam na mensagem em vez de a enviarem a meio.
  send(text.includes('\n') ? `${ESC}[200~${text}${ESC}[201~` : text);
  setTimeout(() => send('\r'), SUBMIT_DELAY_MS);
}

/** Junta as ferramentas seguidas, para o trabalho do agente ocupar uma linha. */
function groups(items: ChatItem[]): ChatItem[][] {
  const result: ChatItem[][] = [];
  for (const item of items) {
    const last = result.at(-1);
    if (item.role === 'Tool' && last?.[0]?.role === 'Tool') last.push(item);
    else result.push([item]);
  }
  return result;
}

function Group({ group, results }: { group: ChatItem[]; results: Map<string, ChatToolResult> }) {
  const first = group[0];
  const last = group.at(-1);
  if (!first || !last) return null;
  if (first.role === 'User' && first.text.startsWith(NOTICE)) return <details className="work"><summary>{tr('Automatic notice to the manager', 'Aviso automático ao gestor')}</summary><p>{first.text.slice(NOTICE.length)}</p></details>;
  if (first.role === 'User') return <div className="me"><p>{first.text}</p></div>;
  if (first.role === 'Agent') return <Markdown text={first.text} />;
  if (first.role === 'Interrupted') return <p className="muted">{tr('Interrupted.', 'Interrompido.')}</p>;
  const failed = group.filter((i) => results.get(i.toolId!)?.failed).length;
  return (
    <details className="work">
      <summary>
        {group.length === 1 ? tr('1 action', '1 acção') : tr(`${group.length} actions`, `${group.length} acções`)}
        {failed > 0 && tr(`, ${failed} failed`, `, ${failed} com erro`)} · {last.tool}{last.text && `: ${last.text}`}
      </summary>
      {group.map((item) => <Action key={item.id} item={item} result={results.get(item.toolId!)} />)}
    </details>
  );
}

function Action({ item, result }: { item: ChatItem; result?: ChatToolResult }) {
  return (
    <details>
      <summary className={result?.failed ? 'error' : ''}>{item.tool}{item.text && `: ${item.text}`}</summary>
      <pre>{item.detail}</pre>
      {result ? <pre>{result.text || tr('No output.', 'Sem resultado.')}</pre> : <small>{tr('No result yet.', 'Ainda sem resultado.')}</small>}
    </details>
  );
}

interface RequestProps { busy: boolean; answer: (body: RequestAnswer) => void; openTerminal: () => void }

function Request({ teamId, session, requestId, ...props }: RequestProps & { teamId: string; session: Session; requestId: string }) {
  const [request, setRequest] = useState<AgentRequest | null>(null);
  const { error, run } = useAction();
  const load = useCallback(() => run(async () => setRequest(await api.agentRequest(teamId, session.id, requestId))), [run, teamId, session.id, requestId]);
  useEffect(() => { void load(); }, [load]);
  if (error) return <div className="banner needs request"><ErrorText>{error}</ErrorText><button onClick={() => void load()}>{tr('Try again', 'Tentar novamente')}</button></div>;
  if (!request) return null;
  return request.kind === 'Question' ? <Questions request={request} {...props} /> : <Permission request={request} where={[session.projectName, session.copy?.branch, request.folder].filter(Boolean).join(' · ')} {...props} />;
}

function Permission({ request, where, busy, answer, openTerminal }: RequestProps & { request: AgentRequest; where: string }) {
  const plan = request.kind === 'Plan';
  return (
    <div className="banner needs request">
      <strong>{plan ? tr('The agent proposes a plan', 'O agente propõe um plano') : tr(`The agent wants to use ${request.tool}`, `O agente quer usar ${request.tool}`)}</strong>
      <small>{tr('In', 'Em')} {where}</small>
      <div className="parts">
        {request.parts.map((part, i) => part.kind === 'Plan' ? <Markdown key={i} text={part.text} />
          : part.kind === 'Description' ? <p key={i} className="muted">{part.text}</p>
          : part.kind === 'File' ? <code key={i}>{part.text}</code>
          : <pre key={i} className={part.kind.toLowerCase()}>{part.text}</pre>)}
      </div>
      {plan && <small>{tr('Once approved, the agent may edit files without asking, depending on the mode it was in before the plan.', 'Depois de aprovado, o agente pode editar ficheiros sem perguntar, conforme o modo em que estava antes do plano.')}</small>}
      {!request.complete && <p>{tr('This request is too large to show in full. Allow it in the terminal.', 'Este pedido é grande de mais para se mostrar inteiro. Permita-o no terminal.')}</p>}
      {request.sessionRules.length > 0 && request.complete && (
        <small>{tr('"In this session" also allows, without asking again:', '"Nesta sessão" também permite, sem voltar a perguntar:')} <code>{request.sessionRules.join(', ')}</code></small>
      )}
      <div className="actions">
        {request.complete
          ? <button className="primary" disabled={busy} onClick={() => answer({ choice: 'AllowOnce' })}>{plan ? tr('Approve plan', 'Aprovar plano') : tr('Allow once', 'Permitir uma vez')}</button>
          : <button onClick={openTerminal}>{tr('Open terminal', 'Abrir terminal')}</button>}
        {request.sessionRules.length > 0 && request.complete && <button disabled={busy} onClick={() => answer({ choice: 'AllowSession' })}>{tr('Allow in this session', 'Permitir nesta sessão')}</button>}
        <button disabled={busy} onClick={() => answer({ choice: 'Refuse' })}>{tr('Refuse', 'Recusar')}</button>
      </div>
    </div>
  );
}

function Questions({ request, busy, answer }: RequestProps & { request: AgentRequest }) {
  const [chosen, setChosen] = useState<Record<string, string[]>>({});
  const [other, setOther] = useState<Record<string, string>>({});
  const textOf = (question: string) => [...(chosen[question] ?? []), ...(other[question]?.trim() ? [other[question].trim()] : [])].join(', ');
  const ready = request.questions.length > 0 && request.questions.every((q) => textOf(q.text));
  return (
    <div className="banner needs request">
      <Form onSubmit={() => answer({ choice: 'Reply', answers: Object.fromEntries(request.questions.map((q) => [q.text, textOf(q.text)])) })}>
        <div className="parts">
          {request.questions.map((q) => (
            <fieldset key={q.text}>
              <legend>{q.text}</legend>
              {q.options.map((o) => (
                <label className="check" key={o.label}>
                  <input type={q.multiple ? 'checkbox' : 'radio'} name={q.text} checked={chosen[q.text]?.includes(o.label) ?? false}
                    onChange={(e) => {
                      setChosen((all) => ({ ...all, [q.text]: !q.multiple ? [o.label] : e.target.checked ? [...(all[q.text] ?? []), o.label] : (all[q.text] ?? []).filter((l) => l !== o.label) }));
                      if (!q.multiple) setOther((all) => ({ ...all, [q.text]: '' }));
                    }} />
                  <span>{o.label}{o.description && <small>{o.description}</small>}</span>
                </label>
              ))}
              <Field label={tr('Another answer', 'Outra resposta')}>
                <input value={other[q.text] ?? ''} onChange={(e) => {
                  const { value } = e.target;
                  setOther((all) => ({ ...all, [q.text]: value }));
                  if (!q.multiple && value) setChosen((all) => ({ ...all, [q.text]: [] }));
                }} />
              </Field>
            </fieldset>
          ))}
        </div>
        <div className="actions">
          <button className="primary" disabled={busy || !ready}>{tr('Answer', 'Responder')}</button>
          <button type="button" disabled={busy} onClick={() => answer({ choice: 'Refuse' })}>{tr('Do not answer', 'Não responder')}</button>
        </div>
      </Form>
    </div>
  );
}
