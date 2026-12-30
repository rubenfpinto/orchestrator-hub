import { errorText } from './i18n';

export type SessionKind = 'Task' | 'Free' | 'Detail' | 'Integrate' | 'Login' | 'Organize' | 'Review' | 'Manager';
export type SessionStatus = 'Running' | 'Ended' | 'Interrupted' | 'Failed' | 'Queued';
export type WaitReason = 'Pc' | 'Project' | 'Account' | 'Hub' | 'Folder';
export type Activity = 'Unknown' | 'Working' | 'NeedsAttention' | 'Waiting';

export interface Project { id: string; name: string; archived: boolean; taskCount: number; defaultAgent: string | null; defaultProfile: string | null; agentLimit: number; readyTasks: Task[]; board: BoardCard[]; plan: ManagerPlan | null }
/** taskFile null = a task ainda não existe. Waiting = parou sem acabar; Done = acabou, por integrar; Completed = integrada. */
export interface PlanStep {
  number: number; kind: SessionKind; taskFile: string | null; title: string; newTask: boolean; role: string | null; model: string | null; effort: string | null; parallel: boolean;
  state: 'Pending' | 'Queued' | 'Running' | 'Waiting' | 'Done' | 'Completed' | 'Failed'; sessionId: string | null;
}
/** integrate: a task que o gestor pede para concluir. */
export interface ManagerPlan { id: string; status: 'Proposed' | 'Approved' | 'Stopped' | 'Complete'; summary: string; steps: PlanStep[]; at: string; integrate: string | null }
/** newTasks: o texto das tasks novas, pelo número do passo. */
export interface PlanDetail { plan: ManagerPlan; newTasks: Record<number, string> }
export type BoardColumn = 'Todo' | 'Doing' | 'Review' | 'Done';
/** branch null = ainda não começou, ou não tem branch próprio. started false em Doing = está na fila. */
export interface BoardCard { file: string; id: string; title: string; column: BoardColumn; branch: string | null; baseBranch: string | null; started: boolean; movedAt: string }
export interface Task { file: string; id: string; title: string; status: string; priority: string; type: string }
export interface ProjectDetail { id: string; branch: string | null; context: string | null; roadmap: string | null; tasks: Task[]; categories: string[]; defaultCategories: string[]; tasksPerPage: number }
export interface TaskChoice { agent: string; profile: string; model: string | null; effort: string | null; categories: string[] | null; /** Null = o predefinido; '' = sem papel. */ role: string | null }
/** defaultFor: o tipo de sessão em que é usado se não se escolher outro. */
export interface Role { id: string; name: string; model: string | null; effort: string | null; canEdit: boolean; defaultFor: SessionKind | null }
export interface RoleDetail { role: Role; instructions: string; version: string; canRestore: boolean }
export interface RoleChange { name: string; model: string | null; effort: string | null; canEdit: boolean; instructions: string; version: string }
export interface TaskDetail { task: Task; body: string; lastChoice: TaskChoice | null; lastReviewChoice: TaskChoice | null }
/** Os caminhos do PC vêm abreviados. */
export interface LaunchPreview { command: string; firstMessage: string; instructions: string; parts: string[]; copy: IsolatedCopy | null; branch: { name: string; base: string | null } | null; role: string | null }
export interface Profile { id: string; label: string; account: string | null }
export interface Agent { id: string; label: string; models: string[]; efforts: string[]; profiles: Profile[]; defaultProfile: string | null; canAddProfiles: boolean; canDenyTools: boolean }
export type SettingOrigin = 'Environment' | 'OrchestratorProject' | 'RepositoryLocal' | 'Repository' | 'Profile' | 'Recommended';
export interface DefaultValue { value: string; from: SettingOrigin; forModel: boolean; label: string | null }
export interface ModelOption { value: string; label: string; older: boolean; note: string | null; efforts: string[]; defaultEffort: DefaultValue | null }
export interface ModelList { source: 'Catalog' | 'Agent' | 'Configuration'; models: ModelOption[]; defaultModel: DefaultValue | null; defaultEffort: DefaultValue | null }
/** loggedIn null = não se conseguiu saber. */
export interface Account { agent: string; profile: string; loggedIn: boolean | null; email: string | null; organization: string | null; plan: string | null }
/** Cópia isolada (git worktree) em que uma sessão trabalha, num branch próprio. */
export interface IsolatedCopy { branch: string; baseBranch: string; mergedAt: string | null; removed: boolean }
export interface CopyDetail { exists: boolean; commits: string[]; files: string[]; uncommitted: string[]; mainBranch: string | null; mainHasChanges: boolean; mainBusy: string | null }
export interface TokenUsage { input: number; cacheWrite: number; cacheRead: number; output: number; responses: number; context: number; model: string | null }
/** Tokens gastos num dia (à hora do PC), por perfil. */
export interface DailyUsage {
  day: string; profiles: { agent: string; profile: string; conversations: number; tokens: TokenUsage }[];
  projects: { projectId: string; conversations: number; tokens: TokenUsage }[] | null;
  /** role '' = sem papel. */
  roles: { role: string; conversations: number; tokens: TokenUsage }[] | null;
}
export interface Session {
  id: string; projectId: string; projectName: string; title: string; kind: SessionKind; taskFile: string | null;
  agent: string; profile: string; model: string | null; effort: string | null; role: string | null;
  status: SessionStatus; activity: Activity; activityMessage: string | null;
  createdAt: string; endedAt: string | null; exitCode: number | null; error: string | null; canResume: boolean; copy: IsolatedCopy | null; usage: TokenUsage | null;
  /** hasChat: a conversa pode ser lida. requestId: o pedido do agente que espera por resposta. */
  hasChat: boolean; requestId: string | null;
  /** account: identifica a conta sem dizer qual é. usesSlot: conta para os limites. wait e queueOrder: só na fila. */
  account: string | null; usesSlot: boolean; wait: WaitReason | null; queueOrder: number | null;
  /** Só no gestor: o que tem por aprovar, e se está à espera dos agentes do plano. */
  asks: 'Plan' | 'Integration' | null; waitsForAgents: boolean;
}
export interface ChatItem { id: number; role: 'User' | 'Agent' | 'Tool' | 'Interrupted'; text: string; at: string | null; toolId: string | null; tool: string | null; detail: string | null }
export interface ChatToolResult { toolId: string; text: string; failed: boolean }
/** Pede-se a parte anterior com before = start e a seguinte com after = end. */
export interface ChatPage { start: number; end: number; hasEarlier: boolean; items: ChatItem[]; results: ChatToolResult[]; restarted: boolean }
export interface AgentRequest {
  id: string; kind: 'Permission' | 'Question' | 'Plan'; tool: string; at: string; folder: string | null;
  parts: { kind: 'Plan' | 'Command' | 'File' | 'Removed' | 'Added' | 'Description' | 'Other'; text: string }[];
  questions: { text: string; options: { label: string; description: string | null }[]; multiple: boolean }[];
  sessionRules: string[]; complete: boolean;
}
export interface RequestAnswer { choice: 'AllowOnce' | 'AllowSession' | 'Refuse' | 'Reply'; answers?: Record<string, string>; message?: string }
export interface ChangedFile { path: string; change: 'Added' | 'Modified' | 'Deleted'; added: number | null; removed: number | null }
/** base: numa cópia isolada, o branch com que se compara. hidden: quantos não se mostram por poderem ter segredos. */
export interface ProjectChanges { branch: string | null; base: string | null; files: ChangedFile[]; hidden: number; more: boolean }
export interface FolderContent { entries: { name: string; isFolder: boolean }[]; hidden: number; more: boolean }
export interface FileText { text: string | null; problem: 'Binary' | 'TooLarge' | null }
/** copy: a sessão cuja cópia isolada se quer ver; sem ela, o repositório principal. */
export interface FilePlace { team: string; project: string; copy?: string }
export interface Team { id: string; name: string; machineName: string; online: boolean; lastSeenAt: string | null; projects: Project[]; agents: Agent[]; sessions: Session[]; usage: DailyUsage | null; agentLimit: number; usageBefore: DailyUsage[]; launchDelaySeconds: number; roles: Role[]; system: string | null }
/** Os limites por conta que foram escolhidos, e o que vale para as outras. */
export interface AccountLimits { default: number; accounts: Record<string, number> }
export interface StartSession { projectId: string; kind: SessionKind; agent: string; profile: string; taskFile?: string; model?: string; effort?: string; isolated?: boolean; integrateSessionId?: string; categories?: string[]; parallel?: boolean; role?: string }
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
const files = <T>(place: FilePlace, what: string, path?: string) => {
  const query = new URLSearchParams();
  if (place.copy) query.set('copy', place.copy);
  if (path !== undefined) query.set('path', path);
  return request<T>('GET', `/api/teams/${place.team}/projects/${id(place.project)}/${what}?${query}`);
};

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
  changes: (place: FilePlace) => files<ProjectChanges>(place, 'changes'),
  fileChanges: (place: FilePlace, path: string) => files<FileText>(place, 'changes/file', path),
  folder: (place: FilePlace, path: string) => files<FolderContent>(place, 'folder', path),
  file: (place: FilePlace, path: string) => files<FileText>(place, 'file', path),
  task: (team: string, project: string, file: string) => request<TaskDetail>('GET', `/api/teams/${team}/projects/${id(project)}/tasks/${id(file)}`),
  /** Só muda de coluna. Null = tira do quadro; Done = integra o branch e apaga o ficheiro da task. */
  moveTask: (team: string, project: string, file: string, column: BoardColumn | null) => request<string>('PUT', `/api/teams/${team}/projects/${id(project)}/board/${id(file)}`, { column }),
  models: (team: string, project: string, agent: string, profile: string) =>
    request<ModelList>('GET', `/api/teams/${team}/projects/${id(project)}/models?agent=${id(agent)}&profile=${id(profile)}`),
  preview: (team: string, body: StartSession) => request<LaunchPreview>('POST', `/api/teams/${team}/sessions/preview`, body),
  start: (team: string, body: StartSession) => request<Session>('POST', `/api/teams/${team}/sessions`, body),
  /** O que está a correr, a última conversa retomada, ou uma nova. */
  openManager: (team: string, project: string, fresh: boolean) => request<Session>('POST', `/api/teams/${team}/projects/${id(project)}/manager?fresh=${fresh}`),
  plan: (team: string, project: string) => request<PlanDetail>('GET', `/api/teams/${team}/projects/${id(project)}/plan`),
  approvePlan: (team: string, project: string, plan: string) => request<ManagerPlan>('POST', `/api/teams/${team}/projects/${id(project)}/plan/approve`, { plan }),
  stopPlan: (team: string, project: string, plan: string) => request<ManagerPlan>('POST', `/api/teams/${team}/projects/${id(project)}/plan/stop`, { plan }),
  resume: (team: string, session: string) => request<Session>('POST', `/api/teams/${team}/sessions/${session}/resume`),
  stop: (team: string, session: string) => request<Session>('POST', `/api/teams/${team}/sessions/${session}/stop`),
  moveToFront: (team: string, session: string) => request<Session>('POST', `/api/teams/${team}/sessions/${session}/front`),
  /** Sem projecto, é o limite do PC. */
  setLimit: (team: string, project: string | null, max: number) =>
    request<number>('PUT', `/api/teams/${team}/limit${project === null ? '' : `?${new URLSearchParams({ project })}`}`, { max }),
  accountLimits: () => request<AccountLimits>('GET', '/api/account-limits'),
  setAccountLimit: (account: string, max: number) => request<void>('PUT', `/api/account-limits/${account}`, { max }),
  chat: (team: string, session: string, from: { before?: number; after?: number }) =>
    request<ChatPage>('GET', `/api/teams/${team}/sessions/${session}/chat?${new URLSearchParams(Object.entries(from).map(([k, v]) => [k, String(v)]))}`),
  agentRequest: (team: string, session: string, requestId: string) => request<AgentRequest>('GET', `/api/teams/${team}/sessions/${session}/requests/${requestId}`),
  answerRequest: (team: string, session: string, requestId: string, body: RequestAnswer) => request<string>('POST', `/api/teams/${team}/sessions/${session}/requests/${requestId}`, body),
  copy: (team: string, session: string) => request<CopyDetail>('GET', `/api/teams/${team}/sessions/${session}/copy`),
  mergeCopy: (team: string, session: string) => request<Session>('POST', `/api/teams/${team}/sessions/${session}/copy/merge`),
  removeCopy: (team: string, session: string, force: boolean) => request<Session>('POST', `/api/teams/${team}/sessions/${session}/copy/remove`, { force }),
  role: (team: string, role: string) => request<RoleDetail>('GET', `/api/teams/${team}/roles/${id(role)}`),
  saveRole: (team: string, role: string, body: RoleChange) => request<RoleDetail>('PUT', `/api/teams/${team}/roles/${id(role)}`, body),
  restoreRole: (team: string, role: string) => request<RoleDetail>('POST', `/api/teams/${team}/roles/${id(role)}/restore`),
  accounts: (team: string, refresh: boolean) => request<Account[]>('GET', `/api/teams/${team}/accounts?refresh=${refresh}`),
  projectFolders: (team: string) => request<string[]>('GET', `/api/teams/${team}/project-folders`),
  addProject: (team: string, folder: string) => request<Project>('POST', `/api/teams/${team}/projects`, { folder }),
  archiveProject: (team: string, project: string, archived: boolean) => request<Project>('PUT', `/api/teams/${team}/projects/${id(project)}/archived`, { archived }),
  createProfile: (team: string, agent: string, label: string) => request<Profile>('POST', `/api/teams/${team}/agents/${id(agent)}/profiles`, { label }),
  renameProfile: (team: string, agent: string, profile: string, label: string) => request<Profile>('PUT', `/api/teams/${team}/agents/${id(agent)}/profiles/${id(profile)}`, { label }),
  setDefaultProfile: (team: string, agent: string, profile: string) => request<Profile>('PUT', `/api/teams/${team}/agents/${id(agent)}/default-profile`, { profile }),
  loginProfile: (team: string, agent: string, profile: string) => request<Session>('POST', `/api/teams/${team}/agents/${id(agent)}/profiles/${id(profile)}/login`),

  pushKey: () => request<{ publicKey: string }>('GET', '/api/push/key'),
  subscribe: (body: { endpoint: string; p256dh: string; auth: string; language: string }) => request<void>('POST', '/api/push/subscribe', body),
  unsubscribe: (endpoint: string) => request<void>('POST', '/api/push/unsubscribe', { endpoint }),
};
