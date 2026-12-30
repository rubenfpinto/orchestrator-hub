export type Language = 'en' | 'pt';

const KEY = 'language';

function initial(): Language {
  const saved = localStorage.getItem(KEY);
  if (saved === 'en' || saved === 'pt') return saved;
  return navigator.language.toLowerCase().startsWith('pt') ? 'pt' : 'en';
}

export const language: Language = initial();
document.documentElement.lang = language;

/** Cada texto fica onde é usado, nas duas línguas. */
export const tr = (en: string, pt: string): string => (language === 'pt' ? pt : en);

export function setLanguage(next: Language): void {
  localStorage.setItem(KEY, next);
  location.reload();
}

const relative = new Intl.RelativeTimeFormat(language, { numeric: 'auto', style: 'short' });

export function ago(date: string): string {
  const seconds = (new Date(date).getTime() - Date.now()) / 1000;
  const units: [Intl.RelativeTimeFormatUnit, number][] = [['day', 86400], ['hour', 3600], ['minute', 60]];
  for (const [unit, size] of units) if (Math.abs(seconds) >= size) return relative.format(Math.round(seconds / size), unit);
  return tr('now', 'agora');
}

const errors: Record<string, [string, string]> = {
  invalid_setup_code: ['The setup code is wrong. It is shown in the hub console.', 'O código de configuração está errado. Aparece na consola do Hub.'],
  invalid_account: ['Use a valid email and a password with at least 12 characters.', 'Use um email válido e uma palavra-passe com pelo menos 12 caracteres.'],
  invalid_code: ['Wrong code. Check that the phone clock is right.', 'Código errado. Confirme que a hora do telemóvel está certa.'],
  invalid_login: ['Wrong email, password or code.', 'Email, palavra-passe ou código errados.'],
  locked_out: ['Too many attempts. Try again in 15 minutes.', 'Demasiadas tentativas. Tente daqui a 15 minutos.'],
  too_many_requests: ['Too many attempts. Wait a minute.', 'Demasiadas tentativas. Espere um minuto.'],
  setup_done: ['The account already exists.', 'A conta já existe.'],
  project_not_found: ['Project not found.', 'Projecto não encontrado.'],
  project_exists: ['This project is already registered.', 'Este projecto já está registado.'],
  project_folder_missing: ['The project folder does not exist on that PC.', 'A pasta do projecto não existe nesse PC.'],
  task_not_found: ['Task not found.', 'Task não encontrada.'],
  task_not_started: ['This task is not in progress, so there is nothing to review or complete.', 'Esta task não está em curso: não há nada para rever nem concluir.'],
  task_has_agent: ['An agent is still working on this task or in the project folder. Wait for it, or stop it first.', 'Ainda há um agente a trabalhar nesta task ou na pasta do projecto. Espere por ele, ou pare-o primeiro.'],
  task_conflict: ['The branch of the task conflicts with the main one. Nothing was changed: ask an agent to resolve it on the branch of the task.', 'O branch da task tem conflitos com o de origem. Nada mudou: peça a um agente para os resolver no branch da task.'],
  task_merge_failed: ['Git refused to complete the task. The work is still on its branch. Check the state of the repository on that PC.', 'O git recusou concluir a task. O trabalho continua no branch dela. Confirme o estado do repositório nesse PC.'],
  task_branch_not_current: ['The project folder is on another branch, so this session cannot continue there.', 'A pasta do projecto está noutro branch: esta sessão não pode continuar nela.'],
  folder_has_changes: ['The project folder has uncommitted changes. Commit or put them away first, so that they are not mixed with the work of the agent.', 'A pasta do projecto tem alterações por commitar. Faça commit ou guarde-as primeiro, para não se misturarem com o trabalho do agente.'],
  task_not_ready: ['This task has to be detailed first.', 'Esta task tem de ser detalhada primeiro.'],
  agent_not_found: ['Agent or profile not found.', 'Agente ou perfil não encontrado.'],
  profiles_not_supported: ['This agent has no way of separating accounts.', 'Este agente não tem forma de separar contas.'],
  category_not_found: ['One of the instruction categories no longer exists. Reload the page.', 'Uma das categorias de instruções já não existe. Recarregue a página.'],
  instructions_missing: ['The instructions of this mode are missing from global/modes on that PC.', 'Faltam as instruções deste modo em global/modes, nesse PC.'],
  role_not_found: ['This role no longer exists on that PC.', 'Este papel já não existe nesse PC.'],
  role_changed: ['This role was changed in the meantime. Copy what you wrote, and open it again to see the current version.', 'Este papel foi mudado entretanto. Copie o que escreveu e abra-o outra vez para ver a versão actual.'],
  manager_not_supported: ['The manager needs Claude Code installed on that PC.', 'O gestor precisa do Claude Code instalado nesse PC.'],
  plan_changed: ['This plan is no longer the current one. See what the manager proposes now.', 'Este plano já não é o actual. Veja o que o gestor propõe agora.'],
  agent_not_installed: ['The agent is not installed on that PC.', 'O agente não está instalado nesse PC.'],
  session_not_found: ['Session not found.', 'Sessão não encontrada.'],
  not_queued: ['This session is no longer in the queue.', 'Esta sessão já não está na fila.'],
  files_need_git: ['The files are shown only for projects in a git repository.', 'Os ficheiros só se mostram em projectos com um repositório git.'],
  file_not_found: ['This file does not exist or cannot be shown.', 'Este ficheiro não existe ou não se pode mostrar.'],
  request_closed: ['This request was already answered or is no longer open.', 'Este pedido já foi respondido ou já não está aberto.'],
  chat_not_available: ['The conversation of this session cannot be read. Use the terminal.', 'A conversa desta sessão não pode ser lida. Use o terminal.'],
  session_running: ['This session is already running.', 'Esta sessão já está a correr.'],
  cannot_resume: ['This session cannot be resumed.', 'Esta sessão não pode ser retomada.'],
  not_a_repository: ['This project is not a git repository: an isolated copy cannot be created.', 'Este projecto não é um repositório git: não dá para criar uma cópia isolada.'],
  not_on_a_branch: ['The repository is not on a branch, or has no commits yet.', 'O repositório não está num branch, ou ainda não tem commits.'],
  task_not_committed: ['The task file has uncommitted changes, so the copy would not have it. Commit it first, or start without an isolated copy.', 'O ficheiro da task tem alterações por commitar e não iria para a cópia. Faça commit dele primeiro, ou inicie sem cópia isolada.'],
  copy_not_found: ['This isolated copy no longer exists.', 'Esta cópia isolada já não existe.'],
  copy_busy: ['An agent is still working in this copy. Stop it first.', 'Ainda há um agente a trabalhar nesta cópia. Pare-o primeiro.'],
  copy_has_work: ['This copy has work that is not integrated.', 'Esta cópia tem trabalho por integrar.'],
  main_on_another_branch: ['The main repository is on another branch. Switch branches before integrating.', 'O repositório principal está noutro branch. Mude de branch antes de integrar.'],
  main_has_changes: ['The main repository has uncommitted changes. Commit them before integrating.', 'O repositório principal tem alterações por commitar. Faça commit delas antes de integrar.'],
  merge_conflict: ['There are conflicts, so the merge was cancelled and nothing changed. Use "Integrate with agent" to resolve them.', 'Há conflitos: o merge foi cancelado e nada mudou. Use "Integrar com agente" para os resolver.'],
  merge_failed: ['Git refused the merge and nothing changed. Use "Integrate with agent" to find out why.', 'O git recusou o merge e nada mudou. Use "Integrar com agente" para perceber porquê.'],
  invalid_request: ['Invalid request.', 'Pedido inválido.'],
  runner_error: ['The PC could not run the command. See the runner log.', 'O PC não conseguiu executar o comando. Veja o log do runner.'],
  team_offline: ['This PC is offline.', 'Este PC está desligado.'],
  team_timeout: ['The PC did not answer in time.', 'O PC não respondeu a tempo.'],
};

export function errorText(code: string): string {
  const text = errors[code];
  return text ? tr(...text) : tr('Something went wrong. Try again.', 'Algo correu mal. Tente novamente.');
}
