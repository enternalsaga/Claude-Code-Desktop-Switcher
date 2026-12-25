// UI-58, UI-62: what a move would change in the copy To has under the same id. Claude to Claude only: the two records
// share the transcript file as long as they name the same session. Pure.
import type { ChatRow } from '../../../bridge';

/** `new`: To has no copy. `unknown`: a last-active time is missing, so the planner decides. */
export type Compare = 'new' | 'newer' | 'same' | 'older' | 'unknown';

export function compareOf(here: Pick<ChatRow, 'activity'>, there?: Pick<ChatRow, 'activity'>): Compare {
  if (!there) return 'new';
  if (here.activity === null || there.activity === null) return 'unknown';
  return here.activity > there.activity ? 'newer' : here.activity < there.activity ? 'older' : 'same';
}

export type Field = 'transcript' | 'title' | 'parent' | 'archived';
/** `new`: To has no copy; no field: the two records show the same chat. */
export type Diff = 'new' | Field[];

const fields: [Field, keyof ChatRow][] = [['transcript', 'cli'], ['title', 'title'], ['parent', 'parentId'], ['archived', 'archived']];

export const diffOf = (here: ChatRow, there?: ChatRow): Diff =>
  there ? fields.filter(([, key]) => here[key] !== there[key]).map(([field]) => field) : 'new';

/** The mark of a row, in either pane. */
export const markWords = (diff: Diff) => (diff === 'new' ? '＋ not there' : diff.length ? `≠ ${diff.join(', ')}` : '✓ shared');

/** Muted when shared, the warning tone for another transcript. */
export const markClass = (diff: Diff) => (diff === 'new' ? 'tm' : !diff.length ? 'tm sh' : diff.includes('transcript') ? 'tm tx' : 'tm');

/** The mark's tooltip, seen from From: `here` is its chat, `there` the copy. The lists name the parents. */
export function markTip(here: ChatRow, there?: ChatRow, hereList: ChatRow[] = [], thereList: ChatRow[] = []): string {
  if (!there) return `Last active: ${here.when} here; not there yet`;
  const diff = diffOf(here, there) as Field[];
  const active = `Last active: ${here.when} here, ${there.when} there`;
  if (!diff.length) return `The content is one shared file. ${active}`;
  const parent = (chat: ChatRow, list: ChatRow[]) => (chat.parentId ? list.find((c) => c.id === chat.parentId)?.title ?? chat.parentId : 'top level');
  const yes = (on: boolean) => (on ? 'yes' : 'no');
  const stands = compareOf(here, there);
  const lines: Record<Field, string> = {
    transcript: stands === 'unknown' ? 'The two sides open different transcripts'
      : stands === 'older' ? 'There it opens a newer transcript; a move would point it back at the older one here'
      : 'There it opens an older transcript; a move points it at this one',
    title: `Title here: ${here.title}; there: ${there.title}`,
    parent: `Parent here: ${parent(here, hereList)}; there: ${parent(there, thereList)}`,
    archived: `Archived here: ${yes(here.archived)}; there: ${yes(there.archived)}`,
  };
  return [...diff.map((f) => lines[f]), active].join('\n');
}

/** UI-62: a move would change something there, without putting older list info back. Another transcript always counts. */
export function needsMove(here: ChatRow, there?: ChatRow): boolean {
  const diff = diffOf(here, there);
  return diff === 'new' || diff.includes('transcript') || (diff.length > 0 && compareOf(here, there) !== 'older');
}

/** The ids of the shown chats a move would change, leaving out `marked` (a staged move, a copy just made). */
export function neededOf(shown: ChatRow[], there: ChatRow[], marked: Set<string>): string[] {
  const twins = new Map(there.map((c) => [c.id, c]));
  return shown.filter((c) => !marked.has(c.id) && needsMove(c, twins.get(c.id))).map((c) => c.id);
}

/** The chats a move leaves out: the copy shows the same chat, or is newer with the same transcript. */
export function skipOf(chats: { id: string }[], here: ChatRow[], there: ChatRow[]): { shared: string[]; newer: string[] } {
  const skipped = { shared: [] as string[], newer: [] as string[] };
  for (const { id } of chats) {
    const from = here.find((c) => c.id === id);
    const to = there.find((c) => c.id === id);
    if (!from || !to) continue;
    const diff = diffOf(from, to) as Field[];
    if (!diff.length) skipped.shared.push(id);
    else if (!needsMove(from, to)) skipped.newer.push(id);
  }
  return skipped;
}
