import { useCallback, useEffect, useState } from 'react';
import { NavLink, Navigate, Route, Routes, useNavigate } from 'react-router';
import { api, type AuthState } from './api';
import { tr } from './i18n';
import { LiveProvider, needsYou, useLive } from './live';
import { BoardPage } from './pages/Board';
import { LimitsPage } from './pages/Limits';
import { Login } from './pages/Login';
import { Home } from './pages/Home';
import { ProjectPage } from './pages/Project';
import { SessionPage } from './pages/Session';
import { SettingsPage } from './pages/Settings';
import { Setup } from './pages/Setup';
import { TeamPage } from './pages/Team';
import { Dot, Logo } from './ui';

export function App() {
  const [auth, setAuth] = useState<AuthState | null>(null);
  const [failed, setFailed] = useState(false);
  const refresh = useCallback(() => {
    setFailed(false);
    api.authState().then(setAuth, () => setFailed(true));
  }, []);
  useEffect(refresh, [refresh]);

  if (failed) {
    return (
      <main className="centered">
        <p>{tr('The hub is not answering.', 'O Hub não está a responder.')}</p>
        <button onClick={refresh}>{tr('Try again', 'Tentar novamente')}</button>
      </main>
    );
  }
  if (!auth) return null;
  if (auth.setupRequired) return <Setup onDone={refresh} />;
  if (!auth.authenticated) return <Login onDone={refresh} />;
  return (
    <LiveProvider onSignedOut={refresh}>
      <Shell />
    </LiveProvider>
  );
}

function Shell() {
  const { teams, connected } = useLive();
  const navigate = useNavigate();
  const waiting = teams?.flatMap((t) => t.sessions).filter(needsYou).length ?? 0;

  useEffect(() => {
    document.title = waiting ? `(${waiting}) Orchestrator` : 'Orchestrator';
  }, [waiting]);

  // Toque numa notificação com a aplicação já aberta.
  useEffect(() => {
    const onMessage = (event: MessageEvent) => {
      if (event.data?.type === 'navigate' && typeof event.data.url === 'string') void navigate(event.data.url);
    };
    navigator.serviceWorker?.addEventListener('message', onMessage);
    return () => navigator.serviceWorker?.removeEventListener('message', onMessage);
  }, [navigate]);

  return (
    <div className="shell">
      <nav className="nav">
        <NavLink to="/" className="brand"><Logo /> <span>Orchestrator</span></NavLink>
        <div className="nav-teams">
          <span className="label">{tr('Teams', 'Equipas')}</span>
          {teams?.map((team) => (
            <NavLink key={team.id} to={`/teams/${team.id}`}>
              <Dot tone={team.online ? 'ok' : 'off'} />
              <span className="ellipsis">{team.name}</span>
              {team.sessions.some(needsYou) && <span className="count">{team.sessions.filter(needsYou).length}</span>}
            </NavLink>
          ))}
        </div>
        <NavLink to="/board" className="nav-board">{tr('Board', 'Quadro')}</NavLink>
        <NavLink to="/limits" className="nav-limits">{tr('Limits', 'Limites')}</NavLink>
        <NavLink to="/settings" className="nav-settings">{tr('Settings', 'Definições')}</NavLink>
      </nav>
      <main className="main">
        {!connected && teams && <p className="banner" role="status">{tr('Reconnecting to the hub…', 'A religar ao Hub…')}</p>}
        {teams && (
          <Routes>
            <Route index element={<Home />} />
            <Route path="teams/:teamId" element={<TeamPage />} />
            <Route path="teams/:teamId/projects/:projectId" element={<ProjectPage />} />
            <Route path="teams/:teamId/sessions/:sessionId" element={<SessionPage />} />
            <Route path="board" element={<BoardPage />} />
            <Route path="limits" element={<LimitsPage />} />
            <Route path="settings" element={<SettingsPage />} />
            <Route path="*" element={<Navigate to="/" replace />} />
          </Routes>
        )}
      </main>
    </div>
  );
}
