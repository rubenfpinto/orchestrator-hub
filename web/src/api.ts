import { errorText } from './i18n';

export type SessionKind = 'Task' | 'Free' | 'Detail';
export type SessionStatus = 'Running' | 'Ended' | 'Interrupted' | 'Failed';
export type Activity = 'Unknown' | 'Working' | 'NeedsAttention' | 'Waiting';

export interface Project { id: string; name: string; archived: boolean; taskCount: number; defaultAgent: string | null; defaultProfile: string | null }
export interface Task { file: string; id: string; title: string; status: string; priority: string; type: string }
export interface ProjectDetail { id: string; branch: string | null; context: string | null; roadmap: string | null; tasks: Task[] }
export interface TaskDetail { task: Task; body: string }
export interface Agent { id: string; label: string; models: string[]; efforts: string[]; profiles: { id: string; label: string }[] }
export interface Session {
  id: string; projectId: string; projectName: string; title: string; kind: SessionKind; taskFile: string | null;
  agent: string; profile: string; model: string | null; effort: string | null;
  status: SessionStatus; activity: Activity; activityMessage: string | null;
  createdAt: string; endedAt: string | null; exitCode: number | null; error: string | null; canResume: boolean;
}
export interface Team { id: string; name: string; machineName: string; online: boolean; lastSeenAt: string | null; projects: Project[]; agents: Agent[]; sessions: Session[] }
export interface StartSession { projectId: string; kind: SessionKind; agent: string; profile: string; taskFile?: string; model?: string; effort?: string }
export interface TerminalSnapshot { data: string; seq: number; live: boolean }
export interface CommandResult<T> { value: T | null; errorCode: string | null; detail: string | null }
export interface AuthState { setupRequired: boolean; authenticated: boolean; email: string | null }

export class ApiError extends Error {
  constructor(readonly code: string, readonly status: number) {
    super(errorText(code));
  }
}

async function request<T>(method: string, path: string, body?: unknown): Promise<T> {
  const response = await fetch(path, {
    method,
    headers: body === undefined ? undefined : { 'Content-Type': 'application/json' },
    body: body === undefined ? undefined : JSON.stringify(body),
  });
  const text = await response.text();
  let data: unknown;
  try {
    data = text ? JSON.parse(text) : undefined;
  } catch {
    data = undefined;
  }
  if (response.ok) return data as T;
  const code = (data as { error?: string } | undefined)?.error ?? (response.status === 429 ? 'too_many_requests' : 'unknown');
  throw new ApiError(code, response.status);
}

const id = encodeURIComponent;

export const api = {
  authState: () => request<AuthState>('GET', '/api/auth/state'),
  setup: (setupCode: string, email: string, password: string) => request<{ key: string; uri: string }>('POST', '/api/auth/setup', { setupCode, email, password }),
  confirmSetup: (setupCode: string, code: string) => request<{ recoveryCodes: string[] }>('POST', '/api/auth/setup/confirm', { setupCode, code }),
  login: (email: string, password: string, code: string) => request<void>('POST', '/api/auth/login', { email, password, code }),
  logout: () => request<void>('POST', '/api/auth/logout'),

  teams: () => request<Team[]>('GET', '/api/teams'),
  pairingCode: () => request<{ code: string; expiresAt: string }>('POST', '/api/teams/pairing-codes'),
  renameTeam: (team: string, name: string) => request<void>('PUT', `/api/teams/${team}`, { name }),
  removeTeam: (team: string) => request<void>('DELETE', `/api/teams/${team}`),
  project: (team: string, project: string) => request<ProjectDetail>('GET', `/api/teams/${team}/projects/${id(project)}`),
  task: (team: string, project: string, file: string) => request<TaskDetail>('GET', `/api/teams/${team}/projects/${id(project)}/tasks/${id(file)}`),
  start: (team: string, body: StartSession) => request<Session>('POST', `/api/teams/${team}/sessions`, body),
  resume: (team: string, session: string) => request<Session>('POST', `/api/teams/${team}/sessions/${session}/resume`),
  stop: (team: string, session: string) => request<Session>('POST', `/api/teams/${team}/sessions/${session}/stop`),

  pushKey: () => request<{ publicKey: string }>('GET', '/api/push/key'),
  subscribe: (body: { endpoint: string; p256dh: string; auth: string; language: string }) => request<void>('POST', '/api/push/subscribe', body),
  unsubscribe: (endpoint: string) => request<void>('POST', '/api/push/unsubscribe', { endpoint }),
};
