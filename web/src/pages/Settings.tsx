import { useEffect, useState } from 'react';
import { api } from '../api';
import { language, setLanguage, tr } from '../i18n';
import { disablePush, enablePush, pushState, type PushState } from '../push';
import { ErrorText, useAction } from '../ui';

export function SettingsPage() {
  const { busy, error, run } = useAction();
  const [push, setPush] = useState<PushState | null>(null);
  useEffect(() => void pushState().then(setPush), []);

  const signOut = async () => {
    // Sem sessão, este dispositivo também deixa de receber avisos.
    if (push === 'on') await disablePush();
    await api.logout();
    location.assign('/');
  };
  return (
    <>
      <header className="page-head"><h1>{tr('Settings', 'Definições')}</h1></header>
      <section>
        <h2>{tr('Notifications on this device', 'Notificações neste dispositivo')}</h2>
        <p>{tr('Get a notification when an agent needs you, finishes or fails.', 'Receba um aviso quando um agente precisar de si, terminar ou falhar.')}</p>
        {push === 'install-first' && <p className="banner">{tr('On iPhone, first use Share → Add to Home Screen and open the app from there.', 'No iPhone, use primeiro Partilhar → Adicionar ao ecrã principal e abra a aplicação a partir daí.')}</p>}
        {push === 'unsupported' && <p className="banner">{tr('This browser does not support notifications.', 'Este browser não suporta notificações.')}</p>}
        {push === 'denied' && <p className="banner">{tr('Notifications are blocked. Allow them in the browser settings for this site.', 'As notificações estão bloqueadas. Autorize-as nas definições do browser para este site.')}</p>}
        {push === 'off' && <button className="primary" disabled={busy} onClick={() => run(async () => setPush(await enablePush()))}>{tr('Turn on', 'Ligar')}</button>}
        {push === 'on' && <button disabled={busy} onClick={() => run(async () => setPush(await disablePush()))}>{tr('Turn off', 'Desligar')}</button>}
        <ErrorText>{error}</ErrorText>
      </section>
      <section>
        <h2>{tr('Language', 'Língua')}</h2>
        <div className="inline">
          <button aria-pressed={language === 'en'} onClick={() => setLanguage('en')}>English</button>
          <button aria-pressed={language === 'pt'} onClick={() => setLanguage('pt')}>Português</button>
        </div>
      </section>
      <section>
        <h2>{tr('Session', 'Sessão')}</h2>
        <button disabled={busy} onClick={() => run(signOut)}>{tr('Sign out', 'Sair')}</button>
      </section>
    </>
  );
}
