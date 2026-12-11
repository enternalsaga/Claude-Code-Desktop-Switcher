// The 16 px line icons of the mockup (option-A), in place of Segoe Fluent Icons.
const paths = {
  play: 'M5 3.5v9l7-4.5z',
  stop: 'M4.5 4.5h7v7h-7z',
  dots: 'M2.6 8a1.2 1.2 0 1 0 2.4 0a1.2 1.2 0 1 0-2.4 0M6.8 8a1.2 1.2 0 1 0 2.4 0a1.2 1.2 0 1 0-2.4 0M11 8a1.2 1.2 0 1 0 2.4 0a1.2 1.2 0 1 0-2.4 0',
  refresh: 'M13 8a5 5 0 1 1-1.6-3.7M13 2.5v3h-3',
  chevD: 'M4 6l4 4 4-4',
  chevR: 'M6 4l4 4-4 4',
  dblL: 'M8 4L4 8l4 4M12 4L8 8l4 4',
  dblR: 'M4 4l4 4-4 4M8 4l4 4-4 4',
  check: 'M3 8.5l3 3 7-7',
  warn: 'M8 2l6.5 11.5h-13zM8 6.5v3M8 11.6v.1',
  info: 'M1.5 8a6.5 6.5 0 1 0 13 0a6.5 6.5 0 1 0-13 0M8 7.2v4.3M8 4.7v.3',
  x: 'M4 4l8 8M12 4l-8 8',
  clock: 'M2 8a6 6 0 1 0 12 0a6 6 0 1 0-12 0M8 4.5V8l2.5 1.5',
  gear: 'M5.2 8a2.8 2.8 0 1 0 5.6 0a2.8 2.8 0 1 0-5.6 0M8 1.5v2M8 12.5v2M1.5 8h2M12.5 8h2M3.4 3.4l1.4 1.4M11.2 11.2l1.4 1.4M3.4 12.6l1.4-1.4M11.2 4.8l1.4-1.4',
  drive: 'M1.5 7h13v5h-13zM1.5 7l2-3.5h9l2 3.5M11.5 9.5h.5',
  storage: 'M2.5 4c0-1.1 2.5-2 5.5-2s5.5.9 5.5 2v8c0 1.1-2.5 2-5.5 2s-5.5-.9-5.5-2zM2.5 4c0 1.1 2.5 2 5.5 2s5.5-.9 5.5-2M2.5 8c0 1.1 2.5 2 5.5 2s5.5-.9 5.5-2',
  plus: 'M8 3v10M3 8h10',
  claude: 'M8 2v12M2 8h12M3.8 3.8l8.4 8.4M12.2 3.8l-8.4 8.4',
  codex: 'M5.5 4L2 8l3.5 4M10.5 4L14 8l-3.5 4M9 3L7 13',
  layers: 'M8 2l6 3-6 3-6-3zM2 8l6 3 6-3M2 11l6 3 6-3',
  folder: 'M1.5 4h4.5l1.5 1.5h7v7.5h-13z',
  trash: 'M3 4.5h10M6 4.5V3h4v1.5M4.5 4.5l.7 9h5.6l.7-9',
  search: 'M2.5 7a4.5 4.5 0 1 0 9 0a4.5 4.5 0 1 0-9 0M10.3 10.3L14 14',
  swap: 'M3 5.5h9.5L10 3M13 10.5H3.5L6 13',
  shortcut: 'M6 3H3v10h10v-3M9 2.5h4.5V7M13.5 2.5L7 9',
  pencil: 'M10.5 2.5l3 3-8 8H2.5v-3z',
  arrowRight: 'M2.5 8h11M9.5 4l4 4-4 4',
  push: 'M8 11V3M5 6l3-3 3 3M3 13.5h10',
  pull: 'M8 3v8M5 8l3 3 3-3M3 13.5h10',
  archive: 'M2 3h12v3H2zM3 6v7h10V6M6.5 9h3',
  eraser: 'M6.5 13.5h7M3 10l6-7 4.5 4-5.5 6.5H6L3 11q-.5-.5 0-1zM6 6.5l4.5 4',
  scissors: 'M2 11.5a2 2 0 1 0 4 0a2 2 0 1 0-4 0M10 11.5a2 2 0 1 0 4 0a2 2 0 1 0-4 0M5.4 10L12 2M10.6 10L4 2',
  lines: 'M3 4h10M3 7h10M3 10h10M3 13h6',
  plusc: 'M1.5 8a6.5 6.5 0 1 0 13 0a6.5 6.5 0 1 0-13 0M8 5v6M5 8h6',
  tree: 'M3 3h4M5 3v9h4M5 7.5h4M11 7.5h2M11 12h2',
  merge: 'M4 2v3.5c0 2.5 4 2.5 4 5.5v3M12 2v3.5c0 2.5-4 2.5-4 5.5',
  top: 'M8 13V4M4 8l4-4 4 4M3 2.5h10',
  ticks: 'M2 5l2 2 3.5-3.5M2 11l2 2 3.5-3.5M9.5 5.5h4.5M9.5 11.5h4.5',
  move: 'M2 8h8M7 5l3 3-3 3M12 3v10',
  term: 'M2 3h12v10H2zM4.5 6.5L6.5 8l-2 1.5M8 10h3',
  fork: 'M4.5 2.5v4c0 2 3.5 2 3.5 4v3M11.5 2.5v4c0 2-3.5 2-3.5 4M4.5 2.5v0M11.5 2.5v0',
};

export type IconName = keyof typeof paths;

const filled = new Set<IconName>(['play', 'stop', 'dots']);

export function Icon({ name, small }: { name: IconName; small?: boolean }) {
  return (
    <svg class={`ic${filled.has(name) ? ' f' : ''}${small ? ' sm' : ''}`} viewBox="0 0 16 16" aria-hidden="true">
      <path d={paths[name]} />
    </svg>
  );
}
