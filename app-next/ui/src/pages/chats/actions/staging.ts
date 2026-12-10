// What is staged and not yet written: one set for the whole window. A staged entry becomes a step of the pipeline at Apply.
import { signal } from '@preact/signals';
import type { ChatsListResult, ChatStep } from '../../../bridge';
import { arrange } from '../../../components/treeDrag/tree';
import { harnesses, profiles } from '../../../shell/store';

export interface ChatRef {
  id: string;
  title: string;
}
export interface Move extends ChatRef {
  from: string;
  to: string;
  /** The chat of the target it goes under (a drop onto a chat in the Transfer view). */
  under?: ChatRef;
}
export interface Reparent extends ChatRef {
  profileId: string;
  /** "" for top level. */
  parentId: string;
  parentTitle: string;
}
export interface Archive extends ChatRef {
  profileId: string;
}
/** newer: keep the newest and archive the others; append: join the transcripts into a new chat. */
export type MergeMode = 'newer' | 'append';
export interface Merge {
  profileId: string;
  mode: MergeMode;
  chats: ChatRef[];
  title: string;
}
export interface Staged {
  moves: Move[];
  parents: Reparent[];
  merges: Merge[];
  archives: Archive[];
}

const none: Staged = { moves: [], parents: [], merges: [], archives: [] };

export const staged = signal<Staged>(none);
/** Chats a finished Apply copied, until the next stage or Discard: "profile|chat" -> target profile. */
export const copied = signal<Record<string, string>>({});

export const profileName = (id: string) => {
  const p = profiles.value.find((x) => x.harness === 'claude' && x.id === id);
  return `${harnesses[0].label} · ${p?.name ?? id}`;
};

export const count = (s: Staged) => s.moves.length + s.parents.length + s.merges.length + s.archives.length;

function set(next: Staged) {
  staged.value = next;
  copied.value = {};
}

export const discard = () => set(none);
export const keepOnly = (next: Staged) => (staged.value = next);

export function stageMove(from: string, to: string, chats: ChatRef[], under?: ChatRef) {
  if (from === to || !chats.length) return;
  const ids = new Set(chats.map((c) => c.id));
  const kept = staged.value.moves.filter((m) => m.from !== from || !ids.has(m.id));
  set({ ...staged.value, moves: [...kept, ...chats.map((c) => ({ ...c, from, to, under }))] });
}

export function unstageParent(profileId: string, ids: string[]) {
  if (!ids.length) return;
  set({ ...staged.value, parents: staged.value.parents.filter((p) => p.profileId !== profileId || !ids.includes(p.id)) });
}

export function stageParent(profileId: string, chats: ChatRef[], parent: ChatRef | null) {
  if (!chats.length) return;
  const ids = new Set(chats.map((c) => c.id));
  const kept = staged.value.parents.filter((p) => p.profileId !== profileId || !ids.has(p.id));
  const added = chats.map((c) => ({ ...c, profileId, parentId: parent?.id ?? '', parentTitle: parent?.title ?? '' }));
  set({ ...staged.value, parents: [...kept, ...added] });
}

export function stageArchive(profileId: string, chats: ChatRef[]) {
  const ids = new Set(chats.map((c) => c.id));
  const kept = staged.value.archives.filter((a) => a.profileId !== profileId || !ids.has(a.id));
  set({ ...staged.value, archives: [...kept, ...chats.map((c) => ({ ...c, profileId }))] });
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
  stepId, kind, chatIds, profileId: null, targetProfileId: null, targetParentId: null, parentId: null, mode: null, title: null, sourceHarness: null, targetHarness: null, ...rest,
});

// a chat that goes under another staged one is copied after it
function parentsFirst(moves: Move[]): Move[] {
  const depth = (m: Move, seen = new Set<Move>()): number => {
    const up = moves.find((x) => x.to === m.to && x.id === m.under?.id);
    return up && !seen.has(up) ? 1 + depth(up, seen.add(m)) : 0;
  };
  return [...moves].sort((a, b) => depth(a) - depth(b));
}

/** Moves first, then re-parents, merges and archives: the pipeline runs the steps in this order. */
export function stepsOf(s: Staged): ChatStep[] {
  const moves = grouped(parentsFirst(s.moves), (m) => `${m.from}|${m.to}|${m.under?.id ?? ''}`).map((g, i) =>
    step(`move-${i}`, 'move', g.map((m) => m.id), { profileId: g[0].from, targetProfileId: g[0].to, targetParentId: g[0].under?.id ?? null }));
  const parents = grouped(s.parents, (p) => `${p.profileId}|${p.parentId}`).map((g, i) =>
    step(`reparent-${i}`, 'reparent', g.map((p) => p.id), { profileId: g[0].profileId, parentId: g[0].parentId }));
  const merges = s.merges.map((m, i) =>
    step(`merge-${i}`, 'merge', m.chats.map((c) => c.id), { profileId: m.profileId, mode: m.mode, title: m.title || null }));
  const archives = grouped(s.archives, (a) => a.profileId).map((g, i) =>
    step(`archive-${i}`, 'archive', g.map((a) => a.id), { profileId: g[0].profileId }));
  return [...moves, ...parents, ...merges, ...archives];
}

/** The tree of a profile as it is drawn: a staged re-parent shows at its new place. */
export function shown(profileId: string, data: ChatsListResult): ChatsListResult {
  const moves = new Map(staged.value.parents.filter((p) => p.profileId === profileId).map((p) => [p.id, p.parentId]));
  return moves.size ? { ...data, chats: arrange(data.chats, moves) } : data;
}

/** What the Move to column of a profile's list says about a chat; "" when nothing is staged for it. */
export function markOf(s: Staged, done: Record<string, string>, profileId: string, chatId: string, short = false): string {
  // the Transfer view names the target without its harness
  const nameOf = (id: string) => (short ? profileName(id).split(' · ')[1] : profileName(id));
  const marks: string[] = [];
  const move = s.moves.find((m) => m.from === profileId && m.id === chatId);
  if (move) marks.push(`→ ${nameOf(move.to)}${move.under ? ` ↳ ${move.under.title}` : ''}`);
  const parent = s.parents.find((p) => p.profileId === profileId && p.id === chatId);
  if (parent) marks.push(parent.parentId ? `↳ ${parent.parentTitle}` : '↰ top level');
  const merge = s.merges.find((m) => m.profileId === profileId && m.chats.some((c) => c.id === chatId));
  if (merge) marks.push(merge.mode === 'newer' ? '⊕ merge into the newer' : '⊕ merge content · append');
  if (s.archives.some((a) => a.profileId === profileId && a.id === chatId)) marks.push('⤓ archive');
  const to = done[`${profileId}|${chatId}`];
  return marks.join(' · ') || (to ? `✓ ${short ? '' : 'copied to '}${nameOf(to)}` : '');
}

const plural = (n: number, word: string) => (n ? `${n} ${word}${n > 1 ? 's' : ''}` : '');

export function summaryOf(s: Staged): string {
  const runs = ([[s.moves, 'moves'], [s.parents, 're-parents'], [s.merges, 'merges'], [s.archives, 'archives']] as const)
    .filter(([list]) => list.length)
    .map(([, name]) => name);
  const kinds = runs.length;
  const targets = new Set(s.moves.map((m) => m.to));
  const text = [plural(s.moves.length, 'move'), plural(s.parents.length, 're-parent'), plural(s.merges.length, 'merge'), plural(s.archives.length, 'archive')].filter(Boolean).join(' · ');
  const to = kinds === 1 && s.moves.length && targets.size === 1 ? ` to ${profileName(s.moves[0].to)}` : '';
  const order = kinds > 1 ? `Apply runs ${runs.join(', then ')}. ` : s.parents.length ? 'Children stay sorted by last activity. ' : '';
  return `${text} staged${to}. ${order}Nothing is written until Apply.`;
}
