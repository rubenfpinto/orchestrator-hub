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
  project_folder_missing: ['The project folder does not exist on that PC.', 'A pasta do projecto não existe nesse PC.'],
  task_not_found: ['Task not found.', 'Task não encontrada.'],
  task_not_ready: ['This task has to be detailed first.', 'Esta task tem de ser detalhada primeiro.'],
  agent_not_found: ['Agent or profile not found.', 'Agente ou perfil não encontrado.'],
  agent_not_installed: ['The agent is not installed on that PC.', 'O agente não está instalado nesse PC.'],
  session_not_found: ['Session not found.', 'Sessão não encontrada.'],
  session_running: ['This session is already running.', 'Esta sessão já está a correr.'],
  cannot_resume: ['This session cannot be resumed.', 'Esta sessão não pode ser retomada.'],
  invalid_request: ['Invalid request.', 'Pedido inválido.'],
  runner_error: ['The PC could not run the command. See the runner log.', 'O PC não conseguiu executar o comando. Veja o log do runner.'],
  team_offline: ['This PC is offline.', 'Este PC está desligado.'],
  team_timeout: ['The PC did not answer in time.', 'O PC não respondeu a tempo.'],
};

export function errorText(code: string): string {
  const text = errors[code];
  return text ? tr(...text) : tr('Something went wrong. Try again.', 'Algo correu mal. Tente novamente.');
}
