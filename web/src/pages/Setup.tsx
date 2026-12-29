import QRCode from 'qrcode';
import { useState } from 'react';
import { api } from '../api';
import { tr } from '../i18n';
import { ErrorText, Field, Form, Logo, useAction } from '../ui';

/** Primeira utilização: conta única, com 2FA obrigatório. */
export function Setup({ onDone }: { onDone: () => void }) {
  const { busy, error, run } = useAction();
  const [setupCode, setSetupCode] = useState('');
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [secret, setSecret] = useState<{ key: string; qr: string } | null>(null);
  const [code, setCode] = useState('');
  const [recovery, setRecovery] = useState<string[] | null>(null);

  if (recovery) {
    return (
      <main className="auth">
        <h1>{tr('Keep these recovery codes', 'Guarde estes códigos de recuperação')}</h1>
        <p>{tr('Each one works once if you lose the phone. They are not shown again.', 'Cada um serve uma vez, se perder o telemóvel. Não voltam a ser mostrados.')}</p>
        <pre className="codes">{recovery.join('\n')}</pre>
        <button className="primary" onClick={onDone}>{tr('I have saved them', 'Já os guardei')}</button>
      </main>
    );
  }

  if (secret) {
    return (
      <main className="auth">
        <h1>{tr('Second factor', 'Segundo factor')}</h1>
        <p>{tr('Scan this with an authenticator app, then enter the 6-digit code.', 'Leia isto com uma aplicação de autenticação e escreva o código de 6 dígitos.')}</p>
        <img className="qr" src={secret.qr} alt={tr('QR code for the authenticator app', 'Código QR para a aplicação de autenticação')} />
        <code className="wrap">{secret.key}</code>
        <Form onSubmit={() => run(async () => setRecovery((await api.confirmSetup(setupCode, code)).recoveryCodes))}>
          <Field label={tr('Code', 'Código')}>
            <input value={code} onChange={(e) => setCode(e.target.value)} inputMode="numeric" autoComplete="one-time-code" required autoFocus />
          </Field>
          <ErrorText>{error}</ErrorText>
          <button className="primary" disabled={busy}>{tr('Confirm', 'Confirmar')}</button>
        </Form>
      </main>
    );
  }

  const create = async () => {
    const { key, uri } = await api.setup(setupCode, email, password);
    setSecret({ key, qr: await QRCode.toDataURL(uri, { width: 220, margin: 2 }) });
  };
  return (
    <main className="auth">
      <Logo />
      <h1>{tr('Create your account', 'Criar a conta')}</h1>
      <p>{tr('The setup code is shown in the hub console.', 'O código de configuração aparece na consola do Hub.')}</p>
      <Form onSubmit={() => run(create)}>
        <Field label={tr('Setup code', 'Código de configuração')}>
          <input value={setupCode} onChange={(e) => setSetupCode(e.target.value)} autoComplete="off" autoCapitalize="characters" required autoFocus />
        </Field>
        <Field label="Email"><input type="email" value={email} onChange={(e) => setEmail(e.target.value)} autoComplete="username" required /></Field>
        <Field label={tr('Password (12 characters or more)', 'Palavra-passe (12 caracteres ou mais)')}>
          <input type="password" value={password} onChange={(e) => setPassword(e.target.value)} autoComplete="new-password" minLength={12} required />
        </Field>
        <ErrorText>{error}</ErrorText>
        <button className="primary" disabled={busy}>{tr('Continue', 'Continuar')}</button>
      </Form>
    </main>
  );
}
