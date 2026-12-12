// What every way into Rename shares: where the name is typed (on the row, or in the dialog) and the write.
import { signal } from '@preact/signals';
import { BridgeFailure, call, type RenameItem, type RenameResult } from '../../../bridge';
import { queueProfiles, runWhenClosed } from '../../../shell/queue';
import { offerLabel } from '../../../shell/queuePlan';
import { statusText } from '../../../shell/statusText';
import { hideNotice, showNotice } from '../../../shell/store';
import { allId, listOf, rowKey, type Harness } from '../all';
import { renameBlock, type RenameTarget } from '../rename';
import { refreshChats, stateOf } from '../store';
import { useRowKey } from './pickKeys';

export interface RenameAsk {
  harness: Harness;
  targets: RenameTarget[];
}

export const renameFor = signal<RenameAsk | null>(null);
/** The row whose title is being typed over. <paramref name="list"/> is the ListView it is in. */
export const editing = signal<{ harness: Harness; target: RenameTarget; list: string; row: string } | null>(null);
/** The menu of a command-line row, at the pointer. */
export const cliMenu = signal<{ x: number; y: number; target: RenameTarget } | null>(null);

export const failureOf = (e: unknown) => (e instanceof BridgeFailure ? statusText(e.code, { message: e.message }).text : String(e));

export async function writeNames(harness: Harness, items: RenameItem[]): Promise<RenameResult[]> {
  return (await call(harness === 'codex' ? 'codexChats.rename' : 'chats.rename', { items })).rows;
}

/** UI-43: the rows only an open profile keeps, and what they would wait for; null when there are none. */
export function renameLater(harness: Harness, items: RenameItem[], results: RenameResult[]) {
  const waiting = results.filter((r) => r.waitFor?.length);
  if (!waiting.length) return null;
  const rows = items.filter((i) => waiting.some((r) => r.profileId === i.profileId && r.chatId === i.chatId));
  const kind = harness === 'codex' ? 'codex' : 'claude';
  const profiles = queueProfiles(kind, [...new Set(waiting.flatMap((r) => r.waitFor!))]);
  const title = rows.length === 1 ? `Rename to \u2018${rows[0].title}\u2019` : `Rename ${rows.length} chats`;
  return { label: offerLabel(profiles), run: () => runWhenClosed({ title, profiles, rename: { harness: kind, items: rows } }) };
}

/** The lists that show these chats read them again. */
export function reread(harness: Harness, targets: RenameTarget[]) {
  const own = targets.map((t) => t.profileId).filter(Boolean).map((id) => listOf(harness, id));
  for (const id of new Set([...own, allId(harness)])) if (stateOf(id).data) void refreshChats(id, true);
}

/** One chat whose row is on screen is typed over there; anything else is the dialog's. */
export function startRename(harness: Harness, targets: RenameTarget[]) {
  const [target] = targets;
  if (targets.length === 1) {
    for (const list of ['chats', 'from']) {
      const rows = [...document.querySelectorAll<HTMLElement>(`#${list} [data-sel]`)].map((r) => r.dataset.sel!);
      // a merged list names its rows by profile and chat
      const row = rows.find((id) => id === target.chatId || id === rowKey(target.profileId, target.chatId));
      if (row) return void (editing.value = { harness, target, list, row });
    }
  }
  renameFor.value = { harness, targets };
}

/** F2 and a double-click: rename these rows, or say why not. With no row there is nothing to say. */
export function askRename(harness: Harness, targets: RenameTarget[]) {
  if (!targets.length) return;
  const why = renameBlock(harness, targets);
  if (why) return showNotice({ id: 'rename-block', kind: 'info', text: why, dismiss: () => hideNotice('rename-block') });
  hideNotice('rename-block');
  startRename(harness, targets);
}

/** F2 in a list renames the highlighted rows, else the focused one. */
export function useRenameKey(list: string, harness: Harness, targetOf: (row: string) => RenameTarget | undefined) {
  useRowKey('F2', list, new Set(), (rows) => askRename(harness, rows.map(targetOf).filter((t) => !!t)));
}
