import { useState, type KeyboardEvent, type ReactNode } from 'react';
import { tr } from './i18n';

/** Caixa de mensagem, com o que se quiser por cima. */
export function Composer({ disabled, onSubmit, placeholder, children }: { disabled: boolean; onSubmit: (text: string) => void; placeholder?: string; children?: ReactNode }) {
  const [text, setText] = useState('');
  const submit = () => {
    if (!text.trim() || disabled) return;
    onSubmit(text);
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
      {children}
      <div className="inline">
        <textarea rows={1} value={text} onChange={(e) => setText(e.target.value)} onKeyDown={onKeyDown}
          placeholder={placeholder ?? tr('Message to the agent', 'Mensagem para o agente')} aria-label={tr('Message to the agent', 'Mensagem para o agente')} />
        <button className="primary" disabled={disabled || !text.trim()} onClick={submit}>{tr('Send', 'Enviar')}</button>
      </div>
    </div>
  );
}
