// The chats page's state, per profile, kept for as long as the window is open. What was read is drawn at once; a job reads again.
import { signal } from '@preact/signals';
import { BridgeFailure, call, runJob, type AllChatsResult, type ChatsListResult } from '../../bridge';
import { statusText } from '../../shell/statusText';
import { hideNotice, showNotice } from '../../shell/store';
import type { Show } from './driveStatus';
import { harnessOfAll, listOf, mergedData, rowKey, type MergedData } from './all';
import { oneAtATime } from './oneAtATime';

export interface Refresh {
  done: number;
  total: number;
  cancel: () => void;
}

export interface ProfileChats {
  data?: ChatsListResult;
  /** Bytes on disk per chat id, filled in after the list; what was known stays until the new answer. */
  sizes?: Record<string, number>;
  refresh?: Refresh;
  ticked: Set<string>;
  collapsed: Set<string>;
  /** Project keys the list is narrowed to; none for all. */
  projects: string[];
  search: string;
  /** The Source filter of a merged list; none for all. */
  sources: string[];
  /** The Show filter, on where the chats stand against Drive. */
  show: Show;
  /** The profile id chosen in the Move-to menu; the next profile until one is chosen. */
  target?: string;
}

const fresh: ProfileChats = { ticked: new Set(), collapsed: new Set(), projects: [], sources: [], search: '', show: 'all' };

export const chats = signal<Record<string, ProfileChats>>({});
/** List | Transfer, for the window as long as it is open. */
export const transferView = signal(false);

/** What the page's state is kept by: the id of a Claude profile, the key (harness|id) of another, whose ids can be the same. */
export const chatsId = (p: { key: string; id: string; harness: string }) => (p.harness === 'claude' ? p.id : p.key);

// "codex|work" is read by codexChats.*, a Claude id by chats.*
function source(chats: string) {
  const [harness, id] = chats.includes('|') ? (chats.split('|') as ['codex' | 'agy', string]) : [null, chats];
  return harness
    ? { list: `${harness}Chats.list` as const, refresh: `${harness}Chats.refresh` as const, sizes: `${harness}Chats.sizes` as const, params: { profileId: id } }
    : { list: 'chats.list' as const, refresh: 'chats.refresh' as const, sizes: 'chats.sizes' as const, params: { profileId: id } };
}

export const stateOf =(profileId: string) => chats.value[profileId] ?? fresh;

export function update(profileId: string, change: Partial<ProfileChats>) {
  chats.value = { ...chats.value, [profileId]: { ...stateOf(profileId), ...change } };
}

export function toggle(set: Set<string>, value: string): Set<string> {
  const next = new Set(set);
  if (!next.delete(value)) next.add(value);
  return next;
}

// a chat or project that is gone is no longer ticked or filtered by
function show(profileId: string, data: ChatsListResult) {
  const ids = new Set(data.chats.map((c) => c.id));
  const keys = new Set(data.projects.map((p) => p.key));
  const { ticked, projects } = stateOf(profileId);
  update(profileId, { data, ticked: new Set([...ticked].filter((id) => ids.has(id))), projects: projects.filter((key) => keys.has(key)) });
}

function report(error: unknown) {
  if (error instanceof BridgeFailure && error.code === 'cancelled') return;
  const text = error instanceof BridgeFailure ? statusText(error.code, { message: error.message }).text : String(error);
  showNotice({ id: 'chats', kind: 'warn', text, dismiss: () => hideNotice('chats') });
}

/**
 * Reads again behind the list, unless that profile is being read already. <paramref>changed</paramref>: something was
 * done to its chats, which a read under way may have missed, so it is read once more after that one.
 */
export const refreshChats = oneAtATime(readAgain);

async function readAgain(profileId: string) {
  const cancel = (): void => job.cancel();
  const all = harnessOfAll(profileId);
  const { refresh, params } = source(profileId);
  const progress = (p: { done: number; total: number }) => update(profileId, { refresh: { done: p.done, total: p.total, cancel } });
  const job = all ? runJob('allChats.refresh', { harness: all }, progress) : runJob(refresh, params, progress);
  update(profileId, { refresh: { done: 0, total: 0, cancel } });
  try {
    const result = await job.result;
    show(profileId, 'unread' in result ? mergedData(result as AllChatsResult) : result);
    hideNotice('chats');
    void readSizes(profileId);
  } catch (error) {
    report(error);
  } finally {
    update(profileId, { refresh: undefined });
  }
}

const sizesOf = async (profileId: string) => {
  const { sizes, params } = source(profileId);
  return (await call(sizes, params)).bytes;
};

// a merged list asks each of its profiles; a chat no profile has stays without a size
async function mergedSizes(list: string, data: MergedData) {
  const harness = harnessOfAll(list)!;
  const profiles = [...new Set(data.chats.map((c) => c.profileId))].filter(Boolean);
  const parts = await Promise.all(profiles.map(async (id) => Object.entries(await sizesOf(listOf(harness, id))).map(([chat, n]) => [rowKey(id, chat), n] as const)));
  return Object.fromEntries(parts.flat());
}

// asked for after the list is drawn, so that it does not wait; an answer for an older list is dropped
async function readSizes(profileId: string) {
  const data = stateOf(profileId).data;
  try {
    const bytes = harnessOfAll(profileId) ? await mergedSizes(profileId, data as MergedData) : await sizesOf(profileId);
    if (stateOf(profileId).data === data) update(profileId, { sizes: bytes });
  } catch (error) {
    report(error);
  }
}

/** The page shows this profile: what the host read before comes first. */
export async function openChats(profileId: string) {
  try {
    const all = harnessOfAll(profileId);
    const { list, params } = source(profileId);
    const cached = all ? mergedData(await call('allChats.list', { harness: all })) : await call(list, params);
    if (cached.loadedAt) show(profileId, cached);
  } catch (error) {
    report(error);
  }
  await refreshChats(profileId);
}
