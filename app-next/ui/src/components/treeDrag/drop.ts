// Where the pointer is, in words of a drop (sc18, sc19, sc25): middle of a row = attach under it, its top or bottom quarter =
// join at that row's level (further left = one level out per step), a group header or the empty list = top level, Alt = merge.
import { chainOf, type TreeRow } from './tree';

export type Drop =
  | { mode: 'none' }
  /** On itself or on one of its own child sessions, or a group header that takes none of the dragged chats. */
  | { mode: 'no'; why?: string }
  /** A group header: the chats are relocated into its folder. This one asks at once instead of staging. */
  | { mode: 'folder'; folder: string; name: string; el: HTMLElement }
  | { mode: 'profile'; profile: string; el: HTMLElement }
  /** `other`: in the second tree (the To pane), not in the one the chats were taken from. */
  | { mode: 'top'; el: HTMLElement; other?: boolean }
  | { mode: 'attach' | 'merge'; over: string; el: HTMLElement; other?: boolean }
  | { mode: 'line'; over: string; el: HTMLElement; level: number; edge: 'top' | 'bottom'; left: number; parent: string; other?: boolean };

export interface Pane {
  /** The id of the list element. */
  list: string;
  profile: string;
  rows: TreeRow[];
}

/** Where the chats were taken from, and the second tree they can be dropped into. */
export interface Source extends Pane {
  ids: string[];
  to?: Pane;
  /** What a group header of this list means: a folder to relocate into, why it takes nothing, or undefined for top level. */
  header?: (folder: string) => { folder: string } | { why: string } | undefined;
  /** Only a folder header takes these chats (Codex: nothing else is staged for them). */
  foldersOnly?: boolean;
}

const step = 18;

export function hitDrop(x: number, y: number, alt: boolean, source: Source): Drop {
  const node = document.elementFromPoint(x, y);
  if (!node || node.closest('dialog')) return { mode: 'none' };
  const band = node.closest<HTMLElement>('.lg[data-folder]');
  const meant = band && band.closest('.lv')?.id === source.list ? source.header?.(band.dataset.folder!) : undefined;
  if (meant) return 'why' in meant ? { mode: 'no', why: meant.why } : { mode: 'folder', folder: meant.folder, name: band!.dataset.name!, el: band! };
  if (source.foldersOnly) return { mode: 'none' };
  const profile = node.closest<HTMLElement>('.side [data-profile]');
  if (profile) return profile.dataset.profile === source.profile ? { mode: 'none' } : { mode: 'profile', profile: profile.dataset.profile!, el: profile };
  const list = node.closest<HTMLElement>('.lv');
  const pane = list?.id === source.list ? source : list && list.id === source.to?.list ? source.to : undefined;
  if (!list || !pane) return { mode: 'none' };
  const other = pane !== source;
  const header = node.closest<HTMLElement>('.lg');
  if (header) return { mode: 'top', el: header, other };
  if (node.closest('.lh')) return { mode: 'top', el: list, other };
  const el = node.closest<HTMLElement>('.lr[data-chat]');
  // UI-63: a row without data-chat is a chat only the target has, and takes nothing
  if (!el) return node.closest('.lr') ? { mode: 'none' } : { mode: 'top', el: list, other };
  const over = el.dataset.chat!;
  const chain = chainOf(pane.rows, over);
  if (chain.some((r) => source.ids.includes(r.id))) return { mode: 'no' };
  const box = el.getBoundingClientRect();
  const f = (y - box.top) / box.height;
  if (f >= 0.25 && f <= 0.75) return { mode: alt ? 'merge' : 'attach', over, el, other };
  const depth = chain.length - 1;
  const start = el.querySelector('.ttl')!.getBoundingClientRect().left + 6;
  const out = Math.max(0, Math.ceil((start + depth * step - x) / step));
  const level = Math.max(0, depth - out);
  return {
    mode: 'line', over, el, other, level, edge: f < 0.25 ? 'top' : 'bottom',
    left: start - box.left + level * step,
    parent: level ? chain[level - 1].id : '',
  };
}

const count = (ids: string[]) => (ids.length === 1 ? 'this chat' : `${ids.length} chats`);

/** The status line while dragging. */
export function hintOf(drop: Drop, source: Source, title: (id: string) => string, profileName: (id: string) => string): string {
  const what = count(source.ids);
  const to = 'other' in drop && drop.other ? source.to!.profile : '';
  const put = to ? `copy ${what} to ${profileName(to)},` : `put ${what}`;
  if (drop.mode === 'no') return `Not here: ${drop.why ?? 'a chat cannot go under itself or its own child sessions'}. · Esc: cancel`;
  if (drop.mode === 'folder') return `Drop: Relocate here… (${what} into ‘${drop.name}’, asks first) · Esc: cancel`;
  if (drop.mode === 'none') return `Dragging ${what} · Esc: cancel`;
  if (drop.mode === 'profile') return `Drop: copy ${what} to ${profileName(drop.profile)} · Esc: cancel`;
  if (drop.mode === 'merge') return `Drop: ${to ? `copy ${what} to ${profileName(to)}, then ` : ''}merge ${to ? 'it' : what} into ‘${title(drop.over)}’ (opens Merge, then stages it) · Release Alt: attach · Esc: cancel`;
  if (drop.mode === 'attach') return `Drop: ${put} under ‘${title(drop.over)}’ · Edge: same level · Alt: merge · Esc: cancel`;
  const parent = drop.mode === 'line' ? drop.parent : '';
  return `Drop: ${put} ${parent ? `at the same level, under ‘${title(parent)}’` : 'at top level'} · Middle: attach · Alt: merge · Esc: cancel`;
}

/** The chip next to the pointer. */
export function chipOf(drop: Drop, ids: string[], title: (id: string) => string): string {
  const what = ids.length === 1 ? title(ids[0]) : `${ids.length} chats`;
  if (drop.mode === 'merge') return `⊕ Merge into ‘${title(drop.over)}’`;
  if (drop.mode === 'attach') return `↳ ${what}`;
  if (drop.mode === 'folder') return `${what} · Relocate here…`;
  if (drop.mode === 'profile') return `→ ${what}`;
  if (drop.mode === 'line') return `${what} · ${drop.parent ? `same level, under ‘${title(drop.parent)}’` : 'top level'}`;
  if (drop.mode === 'top') return `${what} · top level`;
  return what;
}
