// Relocating chats to another folder (UI-47, UI-56): which ticks can be, and what is said. Pure.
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

/** The ticks that are relocated: every chat of a profile. */
export const movable = (targets: RenameTarget[]) => targets.filter((t) => t.profileId);

/** Why none of these ticks can be relocated, or "". The rest of a mixed tick is left out and said so. */
export function relocateBlock(harness: Harness, targets: RenameTarget[]): string {
  if (harness === 'agy') return 'Only Claude and Codex chats can be relocated';
  if (!targets.length) return 'Tick a chat first';
  return movable(targets).length ? '' : cliKeepsFolder;
}

/** What the confirmation says of the chats that are not relocated with the others. */
export const leftOut = (targets: RenameTarget[], moving: RenameTarget[]) => {
  const n = targets.length - moving.length;
  return n ? `${n} other chat${n === 1 ? ' is' : 's are'} left as ${n === 1 ? 'it is' : 'they are'}: a command-line chat keeps the folder it was started in.` : '';
};

/** The lines of the confirmation. `stays`: a picked chat's folder is still there. */
export const confirmLines = (harness: 'claude' | 'codex', folder: string, profiles: string[], stays: boolean) => [
  `Their folder becomes ${folder}`,
  harness === 'claude'
    ? `Changes the chat record in ${profiles.join(', ')}; each profile has to be closed. The transcript stays where it is.`
    : 'Asks Codex to use that folder; the Codex profile has to be closed. The chat file stays as it is.',
  ...(harness === 'claude' ? ['A bare "claude --resume" picker in the new folder will not list the chat; Desktop and "claude --resume <id>" keep working.'] : []),
  'Paths already inside the conversation stay as they were.',
  ...(stays ? [`It will work in ${folder} from now on.`] : []),
];

interface Moved {
  profileId: string;
  chatId: string;
  status: string;
  oldFolder?: string | null;
}

/** What Undo writes: the moved rows, one relocate for each folder they were in. */
export function undoMoves(rows: Moved[]) {
  const folders = new Map<string, { profileId: string; chatId: string }[]>();
  for (const { profileId, chatId, status, oldFolder } of rows) {
    if (status !== 'done' || !oldFolder) continue;
    folders.set(oldFolder, [...(folders.get(oldFolder) ?? []), { profileId, chatId }]);
  }
  return [...folders].map(([folder, items]) => ({ folder, items }));
}

/** The moved rows Undo cannot take back exactly. */
export const byHand = <T extends Moved>(rows: T[]) => rows.filter((r) => r.status === 'done' && !r.oldFolder);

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

/** What a drop on a folder's header relocates, or null: a chat goes to another folder that exists. */
export function dropTarget({ rows, projects, ids, list, sameList, harness }: FolderDrag, folder: string) {
  if (list !== 'chats' || !sameList || harness === 'agy' || !folder) return null;
  if (!projects.some((p) => p.key === folder && !p.missing)) return null;
  const moves = rows.some((r) => ids.includes(r.id) && r.project && r.project !== folder);
  return moves ? { folder, ids } : null;
}

/**
 * What a header of the dragged chats' own list means: the folder to relocate into, why not, or undefined where the header
 * keeps meaning "top level": a child session dropped on the header of the group it is drawn in.
 */
export function headerDrop(drag: FolderDrag, folder: string, drawnIn: (id: string) => string | undefined, isChild: (id: string) => boolean) {
  if (drag.ids.every((id) => drawnIn(id) === folder)) return drag.ids.some(isChild) ? undefined : { why: 'they are in this group already' };
  return dropTarget(drag, folder) ? { folder } : { why: 'a chat can be relocated only to another folder that exists' };
}
