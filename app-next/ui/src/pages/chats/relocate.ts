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
