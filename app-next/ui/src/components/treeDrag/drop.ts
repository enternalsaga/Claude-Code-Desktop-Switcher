// Where the pointer is, in words of a drop (sc18, sc19, sc25): middle of a row = attach under it, its top or bottom quarter =
// join at that row's level (further left = one level out per step), a group header or the empty list = top level, Alt = merge.
import { chainOf, type TreeRow } from './tree';

export type Drop =
  | { mode: 'none' }
  /** On itself or on one of its own child sessions. */
  | { mode: 'no' }
  | { mode: 'profile'; profile: string; el: HTMLElement }
  | { mode: 'top'; el: HTMLElement }
  | { mode: 'attach' | 'merge'; over: string; el: HTMLElement }
  | { mode: 'line'; over: string; el: HTMLElement; level: number; edge: 'top' | 'bottom'; left: number; parent: string };

export interface Source {
  /** The id of the list element the chats were taken from. */
  list: string;
  profile: string;
  ids: string[];
  rows: TreeRow[];
}

const step = 18;

export function hitDrop(x: number, y: number, alt: boolean, source: Source): Drop {
  const node = document.elementFromPoint(x, y);
  if (!node || node.closest('dialog')) return { mode: 'none' };
  const profile = node.closest<HTMLElement>('.side [data-profile]');
  if (profile) return profile.dataset.profile === source.profile ? { mode: 'none' } : { mode: 'profile', profile: profile.dataset.profile!, el: profile };
  const list = node.closest<HTMLElement>('.lv');
  if (!list || list.id !== source.list) return { mode: 'none' };
  const header = node.closest<HTMLElement>('.lg');
  if (header) return { mode: 'top', el: header };
  if (node.closest('.lh')) return { mode: 'top', el: list };
  const el = node.closest<HTMLElement>('.lr[data-chat]');
  if (!el) return { mode: 'top', el: list };
  const over = el.dataset.chat!;
  const chain = chainOf(source.rows, over);
  if (chain.some((r) => source.ids.includes(r.id))) return { mode: 'no' };
  const box = el.getBoundingClientRect();
  const f = (y - box.top) / box.height;
  if (f >= 0.25 && f <= 0.75) return { mode: alt ? 'merge' : 'attach', over, el };
  const depth = chain.length - 1;
  const start = el.querySelector('.ttl')!.getBoundingClientRect().left + 6;
  const out = Math.max(0, Math.ceil((start + depth * step - x) / step));
  const level = Math.max(0, depth - out);
  return {
    mode: 'line', over, el, level, edge: f < 0.25 ? 'top' : 'bottom',
    left: start - box.left + level * step,
    parent: level ? chain[level - 1].id : '',
  };
}

const count = (ids: string[]) => (ids.length === 1 ? 'this chat' : `${ids.length} chats`);

/** The status line while dragging. */
export function hintOf(drop: Drop, ids: string[], title: (id: string) => string, profileName: (id: string) => string): string {
  const what = count(ids);
  if (drop.mode === 'no') return 'Not here: a chat cannot go under itself or its own child sessions. · Esc: cancel';
  if (drop.mode === 'none') return `Dragging ${what} · Esc: cancel`;
  if (drop.mode === 'profile') return `Drop: copy ${what} to ${profileName(drop.profile)} · Esc: cancel`;
  if (drop.mode === 'merge') return `Drop: merge ${what} into ‘${title(drop.over)}’ (opens Merge, then stages it) · Release Alt: attach · Esc: cancel`;
  if (drop.mode === 'attach') return `Drop: put ${what} under ‘${title(drop.over)}’ · Edge: same level · Alt: merge · Esc: cancel`;
  const parent = drop.mode === 'line' ? drop.parent : '';
  return `Drop: put ${what} ${parent ? `at the same level, under ‘${title(parent)}’` : 'at top level'} · Middle: attach · Alt: merge · Esc: cancel`;
}

/** The chip next to the pointer. */
export function chipOf(drop: Drop, ids: string[], title: (id: string) => string): string {
  const what = ids.length === 1 ? title(ids[0]) : `${ids.length} chats`;
  if (drop.mode === 'merge') return `⊕ Merge into ‘${title(drop.over)}’`;
  if (drop.mode === 'attach') return `↳ ${what}`;
  if (drop.mode === 'profile') return `→ ${what}`;
  if (drop.mode === 'line') return `${what} · ${drop.parent ? `same level, under ‘${title(drop.parent)}’` : 'top level'}`;
  if (drop.mode === 'top') return `${what} · top level`;
  return what;
}
