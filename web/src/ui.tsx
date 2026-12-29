import DOMPurify from 'dompurify';
import { marked } from 'marked';
import { useCallback, useMemo, useState, type FormEvent, type ReactNode } from 'react';
import { Link } from 'react-router';
import type { Session, Team } from './api';
import { ago, tr } from './i18n';

export type Tone = 'work' | 'ok' | 'needs' | 'error' | 'off';

export const Dot = ({ tone }: { tone: Tone }) => <span className={`dot ${tone}`} aria-hidden="true" />;

export const Logo = () => (
  <svg width="22" height="22" viewBox="0 0 100 100" aria-hidden="true">
    <path d="M50 25 20 80M50 25v55M50 25l30 55" stroke="currentColor" strokeWidth="6" opacity=".5" />
    <circle cx="50" cy="25" r="17" fill="var(--accent)" />
    {[20, 50, 80].map((x) => <circle key={x} cx={x} cy="80" r="12" fill="currentColor" />)}
  </svg>
);

export function sessionState(s: Session): { tone: Tone; text: string } {
  if (s.status === 'Failed') return { tone: 'error', text: tr('Failed', 'Falhou') };
  if (s.status === 'Interrupted') return { tone: 'off', text: tr('Interrupted', 'Interrompida') };
  if (s.status === 'Ended') return { tone: 'off', text: tr('Ended', 'Terminada') };
  switch (s.activity) {
    case 'Working': return { tone: 'work', text: tr('Working', 'A trabalhar') };
    case 'NeedsAttention': return { tone: 'needs', text: tr('Needs you', 'Precisa de si') };
    case 'Waiting': return { tone: 'ok', text: tr('Waiting for instructions', 'À espera de instruções') };
    default: return { tone: 'work', text: tr('Running', 'A correr') };
  }
}

export function SessionRow({ team, session, showTeam = false }: { team: Team; session: Session; showTeam?: boolean }) {
  const state = sessionState(session);
  return (
    <Link className={`row ${state.tone === 'needs' ? 'highlight' : ''}`} to={`/teams/${team.id}/sessions/${session.id}`}>
      <Dot tone={state.tone} />
      <span className="grow">
        <strong className="ellipsis">{session.title}</strong>
        <small className="ellipsis">{showTeam && `${team.name} · `}{(state.tone === 'needs' && session.activityMessage) || state.text}</small>
      </span>
      <small>{ago(session.endedAt ?? session.createdAt)}</small>
    </Link>
  );
}

export function Markdown({ text }: { text: string }) {
  const html = useMemo(() => DOMPurify.sanitize(marked.parse(text, { async: false })), [text]);
  return <div className="markdown" dangerouslySetInnerHTML={{ __html: html }} />;
}

export const Empty = ({ children }: { children: ReactNode }) => <p className="empty">{children}</p>;

/** Corre uma acção mostrando que está em curso e o erro, se houver. */
export function useAction(): { busy: boolean; error: string | null; run: (action: () => Promise<unknown>) => Promise<void> } {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const run = useCallback(async (action: () => Promise<unknown>) => {
    setBusy(true);
    setError(null);
    try {
      await action();
    } catch (e) {
      setError((e as Error).message);
    } finally {
      setBusy(false);
    }
  }, []);
  return { busy, error, run };
}

export const ErrorText = ({ children }: { children: string | null }) => (children ? <p className="error" role="alert">{children}</p> : null);

export function Form({ onSubmit, children }: { onSubmit: () => void; children: ReactNode }) {
  const submit = (event: FormEvent) => {
    event.preventDefault();
    onSubmit();
  };
  return <form onSubmit={submit}>{children}</form>;
}

export const Field = ({ label, children }: { label: string; children: ReactNode }) => (
  <label className="field"><span className="label">{label}</span>{children}</label>
);

/** Botão que pede uma segunda confirmação antes de fazer algo que não se desfaz. */
export function ConfirmButton({ children, confirm, onConfirm, disabled }: { children: ReactNode; confirm: string; onConfirm: () => void; disabled?: boolean }) {
  const [asking, setAsking] = useState(false);
  return (
    <button className={asking ? 'danger' : ''} disabled={disabled} onBlur={() => setAsking(false)}
      onClick={() => { if (asking) onConfirm(); setAsking(!asking); }}>
      {asking ? confirm : children}
    </button>
  );
}
