// What is staged and not yet written: one set for the whole window. A staged entry becomes a step of the pipeline at Apply.
import { signal } from '@preact/signals';
import type { ChatStep } from '../../../bridge';
import { harnesses, profiles } from '../../../shell/store';

export interface ChatRef {
  id: string;
  title: string;
}
export interface Move extends ChatRef {
  from: string;
  to: string;
}
export interface Reparent extends ChatRef {
  profileId: string;
  /** "" for top level. */
  parentId: string;
  parentTitle: string;
}
export interface Merge {
  profileId: string;
  chats: ChatRef[];
  title: string;
}
export interface Staged {
  moves: Move[];
  parents: Reparent[];
  merges: Merge[];
}

const none: Staged = { moves: [], parents: [], merges: [] };

export const staged = signal<Staged>(none);
/** Chats a finished Apply copied, until the next stage or Discard: "profile|chat" -> target profile. */
export const copied = signal<Record<string, string>>({});

export const profileName = (id: string) => {
  const p = profiles.value.find((x) => x.harness === 'claude' && x.id === id);
  return `${harnesses[0].label} · ${p?.name ?? id}`;
};

export const count = (s: Staged) => s.moves.length + s.parents.length + s.merges.length;

function set(next: Staged) {
  staged.value = next;
  copied.value = {};
}

export const discard = () => set(none);
export const keepOnly = (next: Staged) => (staged.value = next);

export function stageMove(from: string, to: string, chats: ChatRef[]) {
  if (from === to || !chats.length) return;
  const ids = new Set(chats.map((c) => c.id));
  const kept = staged.value.moves.filter((m) => m.from !== from || !ids.has(m.id));
  set({ ...staged.value, moves: [...kept, ...chats.map((c) => ({ ...c, from, to }))] });
}

export function stageParent(profileId: string, chats: ChatRef[], parent: ChatRef | null) {
  const ids = new Set(chats.map((c) => c.id));
  const kept = staged.value.parents.filter((p) => p.profileId !== profileId || !ids.has(p.id));
  const added = chats.map((c) => ({ ...c, profileId, parentId: parent?.id ?? '', parentTitle: parent?.title ?? '' }));
  set({ ...staged.value, parents: [...kept, ...added] });
}

/** A chat is in one merge only: a staged merge that shares a chat gives way. */
export function stageMerge(merge: Merge) {
  const ids = new Set(merge.chats.map((c) => c.id));
  const kept = staged.value.merges.filter((m) => m.profileId !== merge.profileId || !m.chats.some((c) => ids.has(c.id)));
  set({ ...staged.value, merges: [...kept, merge] });
}

function grouped<T>(items: T[], key: (item: T) => string): T[][] {
  const groups = new Map<string, T[]>();
  for (const item of items) groups.set(key(item), [...(groups.get(key(item)) ?? []), item]);
  return [...groups.values()];
}

const step = (stepId: string, kind: string, chatIds: string[], rest: Partial<ChatStep>): ChatStep => ({
  stepId, kind, chatIds, profileId: null, targetProfileId: null, targetParentId: null, parentId: null, mode: null, title: null, ...rest,
});

/** Moves first, then re-parents, then merges: the pipeline runs the steps in this order. */
export function stepsOf(s: Staged): ChatStep[] {
  const moves = grouped(s.moves, (m) => `${m.from}|${m.to}`).map((g, i) =>
    step(`move-${i}`, 'move', g.map((m) => m.id), { profileId: g[0].from, targetProfileId: g[0].to }));
  const parents = grouped(s.parents, (p) => `${p.profileId}|${p.parentId}`).map((g, i) =>
    step(`reparent-${i}`, 'reparent', g.map((p) => p.id), { profileId: g[0].profileId, parentId: g[0].parentId }));
  const merges = s.merges.map((m, i) =>
    step(`merge-${i}`, 'merge', m.chats.map((c) => c.id), { profileId: m.profileId, mode: 'append', title: m.title || null }));
  return [...moves, ...parents, ...merges];
}

/** What the Move to column of a profile's list says about a chat; "" when nothing is staged for it. */
export function markOf(s: Staged, done: Record<string, string>, profileId: string, chatId: string): string {
  const marks: string[] = [];
  const move = s.moves.find((m) => m.from === profileId && m.id === chatId);
  if (move) marks.push(`→ ${profileName(move.to)}`);
  const parent = s.parents.find((p) => p.profileId === profileId && p.id === chatId);
  if (parent) marks.push(parent.parentId ? `↳ ${parent.parentTitle}` : '↰ top level');
  if (s.merges.some((m) => m.profileId === profileId && m.chats.some((c) => c.id === chatId))) marks.push('⊕ merge');
  const to = done[`${profileId}|${chatId}`];
  return marks.join(' · ') || (to ? `✓ copied to ${profileName(to)}` : '');
}

const plural = (n: number, word: string) => (n ? `${n} ${word}${n > 1 ? 's' : ''}` : '');

export function summaryOf(s: Staged): string {
  const kinds = [s.moves, s.parents, s.merges].filter((k) => k.length).length;
  const targets = new Set(s.moves.map((m) => m.to));
  const text = [plural(s.moves.length, 'move'), plural(s.parents.length, 're-parent'), plural(s.merges.length, 'merge')].filter(Boolean).join(' · ');
  const to = kinds === 1 && s.moves.length && targets.size === 1 ? ` to ${profileName(s.moves[0].to)}` : '';
  const order = kinds > 1 ? 'Apply runs moves, then re-parents, then merges. ' : s.parents.length ? 'Children stay sorted by last activity. ' : '';
  return `${text} staged${to}. ${order}Nothing is written until Apply.`;
}
