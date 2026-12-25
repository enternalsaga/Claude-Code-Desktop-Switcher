// UI-58: how a chat of From stands against the copy To has under the same id, by when each was last active. Claude to
// Claude only: the two records share the transcript, so their activity is what differs. Pure.
import type { ChatRow } from '../../../bridge';

/** `new`: To has no copy. `unknown`: a last-active time is missing, so the planner decides. */
export type Compare = 'new' | 'newer' | 'same' | 'older' | 'unknown';

export function compareOf(here: Pick<ChatRow, 'activity'>, there?: Pick<ChatRow, 'activity'>): Compare {
  if (!there) return 'new';
  if (here.activity === null || there.activity === null) return 'unknown';
  return here.activity > there.activity ? 'newer' : here.activity < there.activity ? 'older' : 'same';
}

/** The From row's mark: From's side of it. */
export const fromWords: Record<Compare, string> = { new: '＋ not there', newer: '▲ newer here', same: '＝ same', older: '▼ older here', unknown: '＝ same' };
/** The To row's mark: the copy's side of the same comparison. */
export const toWords: Record<Exclude<Compare, 'new'>, string> = { newer: '▼ older', same: '＝ same', older: '▲ newer', unknown: '＝ same' };

export const markTip = (here: Pick<ChatRow, 'when'>, there?: Pick<ChatRow, 'when'>) =>
  there ? `Last active: ${here.when} here, ${there.when} there` : `Last active: ${here.when} here; not there yet`;

/** UI-60: the ids of the shown chats that are newer here than the copy there, leaving out `staged` (they show a mark, not "▲ newer here"). */
export function newerOf(shown: ChatRow[], there: ChatRow[], staged: Set<string>): string[] {
  const twins = new Map(there.map((c) => [c.id, c]));
  return shown.filter((c) => !staged.has(c.id) && twins.has(c.id) && compareOf(c, twins.get(c.id)) === 'newer').map((c) => c.id);
}

/** The chats a move cannot change: the copy there is the same or newer, under the same title (else it may be renamed). */
export function skipOf(chats: { id: string; title: string }[], here: ChatRow[], there: ChatRow[]): string[] {
  return chats.filter(({ id, title }) => {
    const from = here.find((c) => c.id === id);
    const to = there.find((c) => c.id === id);
    if (!from || !to || to.title !== title) return false;
    const stands = compareOf(from, to);
    return stands === 'same' || stands === 'older';
  }).map((c) => c.id);
}
