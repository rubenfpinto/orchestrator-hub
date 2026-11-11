/**
 * Língua das mensagens que o servidor mostra (erros, títulos das sessões, avisos no terminal).
 * Cada texto é escrito no sítio onde é usado, nas duas línguas: tr('inglês', 'português').
 * A língua vem do campo "language" do settings.json (inglês por omissão).
 */
export type Language = 'en' | 'pt';
export const LANGUAGES: readonly Language[] = ['en', 'pt'];
export const DEFAULT_LANGUAGE: Language = 'en';

let current: Language = DEFAULT_LANGUAGE;

export const isLanguage = (v: unknown): v is Language => v === 'en' || v === 'pt';

export function setLanguage(lang: Language): void {
  current = lang;
}

export function getLanguage(): Language {
  return current;
}

/** O texto na língua actual. */
export function tr(en: string, pt: string): string {
  return current === 'pt' ? pt : en;
}
