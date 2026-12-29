import { useState } from 'react';
import { api } from '../api';
import { tr } from '../i18n';
import { ErrorText, Field, Form, Logo, useAction } from '../ui';

export function Login({ onDone }: { onDone: () => void }) {
  const { busy, error, run } = useAction();
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [code, setCode] = useState('');
  return (
    <main className="auth">
      <Logo />
      <h1>Orchestrator</h1>
      <Form onSubmit={() => run(async () => { await api.login(email, password, code); onDone(); })}>
        <Field label="Email"><input type="email" value={email} onChange={(e) => setEmail(e.target.value)} autoComplete="username" required autoFocus /></Field>
        <Field label={tr('Password', 'Palavra-passe')}>
          <input type="password" value={password} onChange={(e) => setPassword(e.target.value)} autoComplete="current-password" required />
        </Field>
        <Field label={tr('Authenticator or recovery code', 'Código da aplicação ou de recuperação')}>
          <input value={code} onChange={(e) => setCode(e.target.value)} autoComplete="one-time-code" required />
        </Field>
        <ErrorText>{error}</ErrorText>
        <button className="primary" disabled={busy}>{tr('Sign in', 'Entrar')}</button>
      </Form>
    </main>
  );
}
