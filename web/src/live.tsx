import { HubConnection, HubConnectionBuilder, HubConnectionState, LogLevel } from '@microsoft/signalr';
import { createContext, useContext, useEffect, useMemo, useState, type ReactNode } from 'react';
import { api, type Session, type Team } from './api';

interface Live {
  teams: Team[] | null;
  connected: boolean;
  connection: HubConnection;
}

const LiveContext = createContext<Live | null>(null);
const RETRY_MS = 3000;

/** Estado de todas as equipas, actualizado em tempo real pelo Hub. */
export function LiveProvider({ children, onSignedOut }: { children: ReactNode; onSignedOut: () => void }) {
  const [teams, setTeams] = useState<Team[] | null>(null);
  const [connected, setConnected] = useState(false);
  const connection = useMemo(
    () => new HubConnectionBuilder().withUrl('/hubs/app').withAutomaticReconnect({ nextRetryDelayInMilliseconds: () => RETRY_MS }).configureLogging(LogLevel.Error).build(),
    [],
  );

  useEffect(() => {
    let stopped = false;
    const load = async () => {
      try {
        const list = await api.teams();
        if (!stopped) setTeams(list);
      } catch (e) {
        if ((e as { status?: number }).status === 401) onSignedOut();
      }
    };
    connection.on('TeamChanged', (team: Team) =>
      setTeams((all) => (all ? [...all.filter((t) => t.id !== team.id), team].sort((a, b) => a.name.localeCompare(b.name)) : all)));
    connection.on('TeamRemoved', (teamId: string) => setTeams((all) => all?.filter((t) => t.id !== teamId) ?? all));
    connection.onreconnecting(() => setConnected(false));
    connection.onreconnected(() => {
      setConnected(true);
      void load();
    });
    const start = async () => {
      while (!stopped && connection.state !== HubConnectionState.Connected) {
        try {
          await connection.start();
          if (!stopped) setConnected(true);
          await load();
        } catch {
          await load();
          await new Promise((resolve) => setTimeout(resolve, RETRY_MS));
        }
      }
    };
    void start();
    return () => {
      stopped = true;
      connection.off('TeamChanged');
      connection.off('TeamRemoved');
      void connection.stop();
    };
  }, [connection, onSignedOut]);

  const value = useMemo(() => ({ teams, connected, connection }), [teams, connected, connection]);
  return <LiveContext value={value}>{children}</LiveContext>;
}

export function useLive(): Live {
  const live = useContext(LiveContext);
  if (!live) throw new Error('LiveProvider is missing');
  return live;
}

export const isRunning = (s: Session) => s.status === 'Running';
export const isQueued = (s: Session) => s.status === 'Queued';
/** A correr ou à espera de lugar. */
export const isOpen = (s: Session) => isRunning(s) || isQueued(s);
export const needsYou = (s: Session) => isRunning(s) && (s.activity === 'NeedsAttention' || s.asks !== null);
