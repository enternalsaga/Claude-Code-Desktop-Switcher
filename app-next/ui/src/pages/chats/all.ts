// The merged "All" view of a harness (UI-32): what its rows are, and whose actions the ticked ones may take. Pure.
import type { AllChatsResult, ChatRow, ChatsListResult } from '../../bridge';

export type Harness = 'claude' | 'codex' | 'agy';

/** A row of the merged list. Its id names profile and chat: two profiles can list one chat. */
export interface MergedRow extends ChatRow {
  chatId: string;
  /** "" for a chat no profile has (Claude command line). */
  profileId: string;
  profileName: string;
  source: string;
}

export type MergedData = Omit<ChatsListResult, 'chats'> & { chats: MergedRow[]; unread: string[] };

/** What the page's state of a harness' merged list is kept by. */
export const allId = (harness: Harness) => `all|${harness}`;
export const harnessOfAll = (list: string) => (list.startsWith('all|') ? (list.slice(4) as Harness) : undefined);

/** The chats id of a profile's own list. */
export const listOf = (harness: Harness, profileId: string) => (harness === 'claude' ? profileId : `${harness}|${profileId}`);

export const rowKey = (profileId: string, chatId: string) => `${profileId}/${chatId}`;

export const mergedData = (result: AllChatsResult): MergedData => ({
  ...result,
  chats: result.chats.map((c) => ({ ...c, chatId: c.id, id: rowKey(c.profileId, c.id), cli: null, parentId: '', archived: false })),
});

export const sourcesOf = (rows: MergedRow[]) => [...new Set(rows.map((r) => r.source))].sort((a, b) => a.localeCompare(b));

/** The chosen sources that some row still has: another would hide every chat with no entry to untick. */
export const chosenSources = (chosen: string[], rows: MergedRow[]) => {
  const there = new Set(rows.map((r) => r.source));
  return chosen.filter((s) => there.has(s));
};

export const bySource = (chosen: string[]) => (row: MergedRow) => !chosen.length || chosen.includes(row.source);

/** The profile all ticked rows are of, or why there is none. No action is split between profiles. */
export function oneProfile(rows: MergedRow[], ticked: Set<string>): { profileId: string; why?: undefined } | { why: string; profileId?: undefined } {
  const of = new Set(rows.filter((r) => ticked.has(r.id)).map((r) => r.profileId));
  if (!of.size) return { why: 'Tick a chat first' };
  const [profileId] = of;
  return of.size === 1 && profileId ? { profileId } : { why: 'Tick chats of one profile' };
}

/** UI-42A: why Storage's actions cannot take the ticks. Command-line chats alone are taken: Storage acts on them too. */
export function storageBlock(rows: MergedRow[], ticked: Set<string>): string | undefined {
  const of = new Set(rows.filter((r) => ticked.has(r.id)).map((r) => r.profileId));
  if (!of.size) return 'Tick a chat first';
  return of.size > 1 ? 'Tick chats of one profile' : undefined;
}

/** One profile's part of the merged list, with its own chat ids, as its own page would have it. */
export function profileData(data: MergedData, profileId: string): ChatsListResult {
  const chats = data.chats.filter((c) => c.profileId === profileId).map((c) => ({ ...c, id: c.chatId }));
  const keys = new Set(chats.map((c) => c.project));
  return { ...data, chats, projects: data.projects.filter((p) => keys.has(p.key)) };
}
