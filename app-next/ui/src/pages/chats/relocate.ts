// Relocating chats whose folder was not found (UI-47): which ticks can be, and what is said. Pure.
import type { ChatsListResult } from '../../bridge';
import type { Harness, MergedRow } from './all';
import type { RenameTarget } from './rename';

export const cliKeepsFolder = 'A command-line chat keeps the folder it was started in';

/** Whether the group the chat is drawn in is the one whose folder was not found. */
export function folderGone(data: ChatsListResult | null | undefined, chatId: string, profileId = ''): boolean {
  // a merged list names its rows by profile and chat, and keeps the chat's own id apart
  const chat = data?.chats.find((c) => c.id === chatId || ((c as Partial<MergedRow>).chatId === chatId && (c as Partial<MergedRow>).profileId === profileId));
  return !!chat && !!data!.projects.find((p) => p.key === chat.project)?.missing;
}

/** The ticks that are relocated: a chat of a profile whose group's folder was not found. */
export const movable = (targets: RenameTarget[], gone: (t: RenameTarget) => boolean) => targets.filter((t) => t.profileId && gone(t));

/** Why none of these ticks can be relocated, or "". The rest of a mixed tick is left out and said so. */
export function relocateBlock(harness: Harness, targets: RenameTarget[], gone: (t: RenameTarget) => boolean): string {
  if (harness === 'agy') return 'Only Claude and Codex chats can be relocated';
  if (!targets.length) return 'Tick a chat first';
  if (movable(targets, gone).length) return '';
  if (targets.every((t) => !t.profileId)) return cliKeepsFolder;
  return targets.length === 1 ? 'Its folder exists' : 'Their folders exist';
}

/** What the confirmation says of the chats that are not relocated with the others. */
export const leftOut = (targets: RenameTarget[], moving: RenameTarget[]) => {
  const n = targets.length - moving.length;
  return n ? `${n} other chat${n === 1 ? ' is' : 's are'} left as ${n === 1 ? 'it is' : 'they are'}: the folder exists, or it is a command-line chat.` : '';
};

/** A drag over the group headers. `rows` carry the folder of their own chat on disk. */
export interface FolderDrag {
  rows: { id: string; project: string }[];
  projects: { key: string; missing: boolean }[];
  ids: string[];
  /** The list the chats were taken from, and whether the header is in it. */
  list: string;
  sameList: boolean;
  harness: string;
}

/** What a drop on a folder's header relocates, or null: only a chat whose folder is gone goes, to another folder that exists. */
export function dropTarget({ rows, projects, ids, list, sameList, harness }: FolderDrag, folder: string) {
  if (list !== 'chats' || !sameList || harness === 'agy' || !folder) return null;
  if (!projects.some((p) => p.key === folder && !p.missing)) return null;
  const movable = rows.some((r) => ids.includes(r.id) && r.project !== folder && projects.some((p) => p.key === r.project && p.missing));
  return movable ? { folder, ids } : null;
}

/**
 * What a header of the dragged chats' own list means: the folder to relocate into, why not, or undefined where the header
 * keeps meaning "top level": a child session dropped on the header of the group it is drawn in.
 */
export function headerDrop(drag: FolderDrag, folder: string, drawnIn: (id: string) => string | undefined, isChild: (id: string) => boolean) {
  if (drag.ids.every((id) => drawnIn(id) === folder)) return drag.ids.some(isChild) ? undefined : { why: 'they are in this group already' };
  if (dropTarget(drag, folder)) return { folder };
  const gone = drag.rows.some((r) => drag.ids.includes(r.id) && drag.projects.some((p) => p.key === r.project && p.missing));
  return { why: gone ? 'a chat can be relocated only to another folder that exists' : 'only a chat whose folder was not found can be relocated' };
}
