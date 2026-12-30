/*
 * Os desenhos da sala, como texto SVG: cada secretária é um. A roupa e os móveis são cinzentos; a cor é só a luz do estado.
 * Só entram aqui valores deste ficheiro: nunca texto vindo de fora, porque isto vai directamente para a página.
 */
export type Pose = 'work' | 'needs' | 'done' | 'error' | 'queued';
type Seated = Exclude<Pose, 'queued'>;

const TONES: Record<Seated, string> = { work: '#6798ff', needs: '#ffb224', done: '#5ad1a0', error: '#ff8a8a' };
const SKIN = ['#c99a7c', '#8a5a3f', '#e0b698', '#a97452', '#6b4431', '#d3a583'];
const HAIR = ['#2a211d', '#15110f', '#7a5a3c', '#3b2a22', '#0f0d0c', '#8c8782'];
const CLOTH = ['#4a4a4e', '#5b5752', '#3f4447', '#66625f', '#4d4650', '#565b58'];

const FRINGE = 'M79 63 Q75 35 100 35 Q125 35 121 63 Q118 50 108 50 Q95 53 87 49 Q81 53 79 63Z';
const LOOKS: Record<string, { under?: (hair: string) => string; over: (hair: string) => string }> = {
  short: { over: (h) => `<path d="${FRINGE}" fill="${h}"/>` },
  curly: { over: (h) => `<g fill="${h}">${[[82, 50, 9], [88, 41, 10], [100, 37, 11], [112, 41, 10], [118, 50, 9]].map(([x, y, r]) => `<circle cx="${x}" cy="${y}" r="${r}"/>`).join('')}</g>` },
  long: { under: (h) => `<rect x="73" y="37" width="54" height="64" rx="24" fill="${h}"/>`, over: (h) => `<path d="${FRINGE}" fill="${h}"/>` },
  bun: { under: (h) => `<circle cx="100" cy="30" r="10" fill="${h}"/>`, over: (h) => `<path d="${FRINGE}" fill="${h}"/>` },
  beanie: { over: () => '<path d="M78 56 Q78 32 100 32 Q122 32 122 56Z" fill="#6f6f74"/><rect x="76" y="51" width="48" height="8" rx="4" fill="#85858b"/>' },
  beard: { over: (h) => `<path d="M80 66 Q82 91 100 91 Q118 91 120 66 Q111 75 100 75 Q89 75 80 66Z" fill="${h}"/><path d="M80 56 Q80 37 100 37 Q120 37 120 56 Q112 45 100 45 Q88 45 80 56Z" fill="${h}"/>` },
};

// Ícone na tampa do portátil: o papel de cada um.
const ICONS: Record<string, string> = {
  architect: '<path d="M-8 7L0 -8L8 7M-5 1h10"/>',
  developer: '<path d="M-4 -5l-6 6 6 6M4 -5l6 6-6 6"/>',
  reviewer: '<circle cx="-1" cy="-1" r="6"/><path d="M4 4l5 5"/>',
  designer: '<path d="M-7 8l2-6L5 -8l4 4L-1 6z"/>',
  tests: '<path d="M-3 -8h6M-2 -8v6L-8 7h16L2 -2v-6"/>',
  manager: '<circle cx="0" cy="-6" r="3"/><circle cx="-8" cy="6" r="2.5"/><circle cx="8" cy="6" r="2.5"/><path d="M-1.500 -3.500L-7 4M1.500 -3.500L7 4"/>',
  documentation: '<path d="M0 -5Q-5 -8-9 -6V6Q-5 4 0 7Q5 4 9 6V-6Q5 -8 0 -5V7"/>',
};
/** Sem papel, ou com um que não vem com o programa. */
const ANY_ROLE = '<path d="M-8 -5l5 5-5 5M0 6h8"/>';
const PROPS: Record<string, string> = {
  architect: '<g fill="#8d8d8d"><path d="M28 128l6-34h7l-5 34z"/><path d="M38 128l3-40h7l-2 40z" fill="#b5b5b5"/><path d="M50 128l-2-30h7l4 30z" fill="#6f6f6f"/></g>',
  developer: '<path d="M30 128l3-16h18l3 16z" fill="#4a4a4a"/><g fill="#55605a"><ellipse cx="42" cy="100" rx="6" ry="13"/><ellipse cx="33" cy="106" rx="5" ry="10" transform="rotate(-35 33 106)"/><ellipse cx="51" cy="106" rx="5" ry="10" transform="rotate(35 51 106)"/></g>',
  reviewer: '<g fill="#d8d8d8"><rect x="26" y="123" width="34" height="5" rx="1"/><rect x="29" y="117" width="32" height="5" rx="1" fill="#b5b5b5"/><rect x="25" y="111" width="34" height="5" rx="1" fill="#8d8d8d"/></g>',
  designer: '<rect x="32" y="108" width="18" height="20" rx="3" fill="#4f4f4f"/><g stroke-width="3" stroke-linecap="round"><path d="M37 108l-4-18" stroke="#9a9a9a"/><path d="M41 108V86" stroke="#d0d0d0"/><path d="M45 108l5-17" stroke="#787878"/></g>',
  tests: '<path d="M36 98h10v8l9 18q1 4-3 4H30q-4 0-3-4l9-18z" fill="#2c2c2c" stroke="#8d8d8d" stroke-width="2"/><path d="M32 117h18l4 8H28z" fill="#8d8d8d"/>',
  manager: '<g><rect x="28" y="90" width="30" height="38" rx="2" fill="#8d8d8d"/><rect x="37" y="86" width="12" height="7" rx="2" fill="#4f4f4f"/><path d="M33 101h20M33 109h20M33 117h13" stroke="#2c2c2c" stroke-width="2.500"/></g>',
  documentation: '<g><rect x="26" y="98" width="9" height="30" fill="#5d5d5d"/><rect x="36" y="92" width="8" height="36" fill="#7d7d7d"/><rect x="45" y="101" width="10" height="27" fill="#474747"/></g>',
};
const EXTRAS: Record<string, string> = {
  headphones: '<path d="M78 64Q76 31 100 31Q124 31 122 64" fill="none" stroke="#a5a5a5" stroke-width="4"/><rect x="73" y="57" width="9" height="17" rx="4" fill="#c4c4c4"/><rect x="118" y="57" width="9" height="17" rx="4" fill="#c4c4c4"/>',
  glasses: '<g fill="rgb(255 255 255 / .12)" stroke="#e4e4e4" stroke-width="1.8"><rect x="84" y="58" width="14" height="11" rx="4"/><rect x="102" y="58" width="14" height="11" rx="4"/><path d="M98 62h4"/></g>',
};

const arm = (d: string, cloth: string) => `<path d="${d}" fill="none" stroke="${cloth}" stroke-width="13" stroke-linecap="round"/>`;
const hand = (x: number, y: number, skin: string) => `<circle cx="${x}" cy="${y}" r="7" fill="${skin}"/>`;
const POSES: Record<Seated, (cloth: string, skin: string) => { front: string; mouth: string }> = {
  work: (c, s) => ({ front: `<g class="type-l">${arm('M65 114Q55 124 66 126', c)}${hand(73, 126, s)}</g><g class="type-r">${arm('M135 114Q145 124 134 126', c)}${hand(127, 126, s)}</g>`, mouth: '<path d="M95 77h10"/>' }),
  needs: (c, s) => ({ front: `${arm('M65 114Q55 124 66 126', c)}${hand(73, 126, s)}<g class="wave">${arm('M134 114Q154 100 152 66', c)}${hand(152, 54, s)}</g>`, mouth: '<ellipse cx="100" cy="77" rx="3.5" ry="4" fill="#3a1f18" stroke="none"/>' }),
  done: (c, s) => ({ front: `${arm('M65 114Q55 124 66 126', c)}${hand(73, 126, s)}${arm('M135 114Q150 120 146 108', c)}<rect x="138" y="88" width="16" height="17" rx="3" fill="#e4e4e4"/><path d="M154 92q8 4 0 9" fill="none" stroke="#e4e4e4" stroke-width="3"/>${hand(146, 105, s)}<path class="steam" d="M143 83q-3-4 0-8t0-8M150 83q-3-4 0-8t0-8" fill="none" stroke="#8a8a8a" stroke-width="1.6" stroke-linecap="round"/>`, mouth: '<path d="M93 75q7 6 14 0"/>' }),
  error: (c, s) => ({ front: `${arm('M66 116Q46 82 74 62', c)}${hand(78, 57, s)}${arm('M134 116Q154 82 126 62', c)}${hand(122, 57, s)}`, mouth: '<path d="M93 79q7-6 14 0"/>' }),
};
const BUBBLES: Record<Seated, string> = {
  work: '<g class="typing" fill="#6798ff"><circle cx="154" cy="30" r="3"/><circle cx="164" cy="30" r="3"/><circle cx="174" cy="30" r="3"/></g>',
  needs: '<g class="call"><path d="M146 6h34q8 0 8 8v18q0 8-8 8h-14l-9 9v-9h-11q-8 0-8-8V14q0-8 8-8z" fill="#ffb224"/><path d="M163 13v14M163 33v.5" stroke="#0a0a0a" stroke-width="4.5" stroke-linecap="round"/></g>',
  done: '<circle cx="164" cy="28" r="12" fill="#5ad1a0"/><path d="M158 28l4.5 4.5 8-9" fill="none" stroke="#0a0a0a" stroke-width="3" stroke-linecap="round" stroke-linejoin="round"/>',
  error: '<circle cx="164" cy="28" r="12" fill="#ff8a8a"/><path d="M159.500 23.500l9 9M168.500 23.500l-9 9" stroke="#0a0a0a" stroke-width="3" stroke-linecap="round"/>',
};

const HAIRSTYLES = Object.values(LOOKS);
const ACCESSORIES = ['', '', ...Object.values(EXTRAS)];

/** Um número que depende só do texto: a mesma sessão tem sempre a mesma cara. */
function hash(text: string): number {
  let value = 2166136261;
  for (let i = 0; i < text.length; i++) value = Math.imul(value ^ text.charCodeAt(i), 16777619);
  return (value ^ (value >>> 15)) >>> 0;
}

/** Uma secretária. O id só escolhe o aspecto da personagem; não é escrito no desenho. */
export function deskSvg(id: string, role: string | null, pose: Pose): string {
  const desk = `<ellipse cx="100" cy="176" rx="88" ry="8" fill="#000" opacity=".5"/>
    <rect x="24" y="138" width="152" height="36" fill="#232323"/><path d="M24 138h152v5H24z" fill="#000" opacity=".25"/>
    <rect x="12" y="128" width="176" height="11" rx="3" fill="#3a3a3a"/><path d="M15 128.8h170" stroke="#5c5c5c" stroke-width="1.5"/>`;
  if (pose === 'queued') return `<svg viewBox="0 0 200 186" aria-hidden="true"><g fill="none" stroke="#6a6a6a" stroke-width="2" stroke-dasharray="5 5"><rect x="80" y="41" width="40" height="46" rx="19"/><path d="M61 128Q59 100 88 94h24q29 6 27 34"/></g>${desk}<rect x="70" y="123" width="60" height="5" rx="2" fill="#4a4a4a"/></svg>`;
  const seed = hash(id);
  const pick = <T,>(list: T[], shift: number) => list[(seed >>> shift) % list.length]!;
  const [skin, hair, cloth, tone] = [pick(SKIN, 0), pick(HAIR, 4), pick(CLOTH, 8), TONES[pose]];
  const style = pick(HAIRSTYLES, 12);
  const { front, mouth } = POSES[pose](cloth, skin);
  const glow = `glow-${seed}`;
  const known = role !== null && Object.hasOwn(ICONS, role) ? role : null;
  return `<svg viewBox="0 0 200 186" aria-hidden="true">
    <defs><radialGradient id="${glow}"><stop offset="0" stop-color="${tone}" stop-opacity=".62"/><stop offset="1" stop-color="${tone}" stop-opacity="0"/></radialGradient></defs>
    <ellipse cx="100" cy="96" rx="98" ry="84" fill="url(#${glow})" opacity=".5"/>
    <rect x="68" y="66" width="64" height="66" rx="16" fill="#1d1d1d" stroke="#333" stroke-width="2"/>${style.under?.(hair) ?? ''}
    <path d="M61 134Q59 100 88 94h24q29 6 27 40z" fill="${cloth}"/>
    <rect x="93" y="78" width="14" height="20" fill="${skin}"/><path d="M93 86h14v5q-7 4-14 0z" fill="#000" opacity=".22"/>
    <rect x="80" y="41" width="40" height="46" rx="19" fill="${skin}"/>${style.over(hair)}
    <g class="eyes" fill="#17110f"><circle cx="91.5" cy="64" r="2.4"/><circle cx="108.5" cy="64" r="2.4"/></g>
    <g fill="none" stroke="#3a1f18" stroke-width="2" stroke-linecap="round">${mouth}</g>${pick(ACCESSORIES, 16)}
    <ellipse cx="100" cy="98" rx="44" ry="42" fill="url(#${glow})"/>
    ${desk}${known ? PROPS[known] : ''}
    <path d="M69 128l5-31q.5-3 3.5-3h45q3 0 3.5 3l5 31z" fill="#2c2c2e" stroke="${tone}" stroke-width="1.6"/>
    <g transform="translate(100 111)" fill="none" stroke="#d8d8d8" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">${known ? ICONS[known] : ANY_ROLE}</g>
    ${front}${BUBBLES[pose]}</svg>`;
}

export const windowSvg = '<svg class="window" viewBox="0 0 150 96" aria-hidden="true"><rect x="2" y="2" width="146" height="86" rx="3" fill="#0b0d13" stroke="#4a4a4a" stroke-width="4"/><circle cx="114" cy="26" r="9" fill="#d8d8d8"/><circle cx="110" cy="23" r="8" fill="#0b0d13"/><g fill="#1d2029"><path d="M4 86V58h20v-12h18v24h14V40h22v30h16V54h24v18h14V60h14v26z"/></g><g fill="#7a7566"><path d="M30 52h3v3h-3zM36 60h3v3h-3zM62 48h3v3h-3zM69 48h3v3h-3zM62 58h3v3h-3zM102 60h3v3h-3zM110 66h3v3h-3zM12 66h3v3h-3zM136 68h3v3h-3z"/></g><path d="M75 4v82" stroke="#4a4a4a" stroke-width="3"/><rect y="88" width="150" height="6" rx="2" fill="#3a3a3a"/></svg>';
