// Where each chat of a profile stands against Drive, taken from the rows the Drive page reads.
import { computed } from '@preact/signals';
import type { IconName } from '../../components/Icon';
import type { ChatRow } from '../../bridge';
import { drive } from '../drive/store';
import { harnessOfAll, type MergedRow } from './all';

export type Tone = 'ok' | 'push' | 'pull' | 'both' | 'off';
/** `move`: the Transfer view's "Needs move", which view.ts filters by the target's list, not by Drive. */
export type Show = 'all' | 'need' | 'off' | 'on' | 'move';

export interface Mark {
  tone: Tone;
  /** Machine and profile the Drive copy came from; '' for a chat that is not on Drive. */
  from: string;
}

export const driveWords: Record<Tone, [label: string, icon: IconName]> = {
  ok: ['Synced', 'check'],
  push: ['Push', 'push'],
  pull: ['Pull', 'pull'],
  both: ['Both changed', 'warn'],
  off: ['Not on Drive', 'drive'],
};

export const shows: [Show, string][] = [['all', 'All'], ['need', 'Needs action'], ['off', 'Not on Drive'], ['on', 'On Drive']];

const tones: Record<string, Tone> = { UpToDate: 'ok', LocalNewer: 'push', DriveNewer: 'pull', Diverged: 'both' };

const byProfile = computed(() => {
  const view = drive.value;
  if (!view) return undefined;
  const all = new Map<string, Map<string, Mark>>();
  for (const row of view.rows)
    for (const copy of row.copies) {
      const marks = all.get(copy.profileId) ?? new Map<string, Mark>();
      all.set(copy.profileId, marks.set(copy.chatId, { tone: tones[copy.status], from: row.from }));
    }
  return all;
});

/** How a chat of the profile stands; undefined while Drive has not been read. */
export type MarkOf = (chatId: string) => Mark | undefined;

export function marksOf(profileId: string): MarkOf | undefined {
  const all = byProfile.value;
  // only Claude chats have Drive copies: another harness ("codex|work") gets no mark, not "Not on Drive"
  if (!all || profileId.includes('|')) return undefined;
  const marks = all.get(profileId);
  return (chatId) => marks?.get(chatId) ?? { tone: 'off', from: '' };
}

/** The marks of the list on screen: a merged list asks each row's own profile. */
export function marksFor(list: string, rows: ChatRow[]): MarkOf | undefined {
  const all = harnessOfAll(list);
  if (!all) return marksOf(list);
  // only Claude has Drive copies
  if (all !== 'claude' || !byProfile.value) return undefined;
  const byId = new Map((rows as MergedRow[]).map((r) => [r.id, r]));
  return (id) => {
    const row = byId.get(id)!;
    return marksOf(row.profileId)!(row.chatId);
  };
}

export function showsChat(show: Show, mark: Mark): boolean {
  if (show === 'need') return mark.tone === 'pull' || mark.tone === 'both';
  if (show === 'off') return mark.tone === 'off';
  return show === 'all' || show === 'move' || mark.tone !== 'off';
}
