// UI-47, UI-56: chats are pointed at another folder. A folder picker, then a confirmation that names the folder and the
// profiles written to, then the write; the result is told per chat, with Undo.
import { signal } from '@preact/signals';
import { call, type QueueEntry } from '../../../bridge';
import { Dialog } from '../../../components/Dialog';
import { tell } from '../../../dialogs/profile/store';
import { dismissEntry, endedAction, queueProfiles, runWhenClosed } from '../../../shell/queue';
import { offerLabel } from '../../../shell/queuePlan';
import { hideNotice, showNotice } from '../../../shell/store';
import { allId, listOf, type Harness } from '../all';
import type { RenameTarget } from '../rename';
import { byHand, confirmLines, folderGone, leftOut, movable, relocateBlock, undoMoves } from '../relocate';
import { stateOf } from '../store';
import { reasonText } from './reasons';
import { failureOf, reread } from './renaming';

interface Ask {
  harness: 'claude' | 'codex';
  moving: RenameTarget[];
  folder: string;
  profiles: string[];
  left: string;
  stays: boolean;
}

export const relocateFor = signal<Ask | null>(null);

/** Whether the folder of the chat's group was not found, by the list of its profile or else the merged one. */
export const goneOf = (harness: Harness) => (t: RenameTarget) =>
  folderGone(stateOf(listOf(harness, t.profileId)).data, t.chatId) || folderGone(stateOf(allId(harness)).data, t.chatId, t.profileId);

/** Why these chats cannot be relocated, or "". */
export const blockOf = relocateBlock;

/** The picker (none when the folder is given, as a drop does), then the confirmation. Command-line chats are left out; the
 * confirmation says how many. */
export async function startRelocate(harness: Harness, targets: RenameTarget[], folder?: string) {
  if (harness === 'agy' || blockOf(harness, targets)) return;
  const moving = movable(targets);
  hideNotice('relocate');
  try {
    const path = folder ?? (await call('dialog.pickFolder', { title: 'Choose the folder these chats belong in', initial: null })).path;
    if (!path) return;
    const { profiles } = harness === 'claude'
      ? await call('chats.relocate.profiles', { items: moving.map(({ profileId, chatId }) => ({ profileId, chatId })) })
      : { profiles: [] };
    relocateFor.value = { harness, moving, folder: path, profiles: profiles.map((p) => p.name), left: leftOut(targets, moving),
      stays: moving.some((t) => !goneOf(harness)(t)) };
  } catch (error) {
    tell('relocate', 'warn', failureOf(error));
  }
}

/** UI-47B: the rows refused "profile-running", and what they wait for; null when there are none. Claude names the profiles, a Codex chat is its profile's. */
export function relocateLater(harness: 'claude' | 'codex', folder: string, rows: { profileId: string; chatId: string; reason: string; waitFor?: string[] | null }[], moving: RenameTarget[]) {
  const waiting = rows.filter((r) => r.reason === 'profile-running');
  if (!waiting.length) return null;
  const items = waiting.map(({ profileId, chatId }) => ({ profileId, chatId }));
  const profiles = queueProfiles(harness, [...new Set(waiting.flatMap((r) => r.waitFor?.length ? r.waitFor : [r.profileId]))]);
  const title = items.length === 1 ? `Relocate ${moving.find((t) => t.chatId === items[0].chatId)?.title ?? 'a chat'}` : `Relocate ${items.length} chats`;
  return { label: offerLabel(profiles), run: () => runWhenClosed({ title, profiles, relocate: { harness, items, folder } }) };
}

type Item = { profileId: string; chatId: string };
type Row = Item & { status: string; reason: string; waitFor?: string[] | null; oldFolder?: string | null };

const write = async (harness: 'claude' | 'codex', items: Item[], folder: string): Promise<Row[]> =>
  (harness === 'claude' ? await call('chats.relocate', { items, folder }) : await call('codexChats.relocate', { items, folder })).rows;

/** Writes each move and tells them together. `undo`: the done notice offers the way back. */
async function move(harness: 'claude' | 'codex', moves: { folder: string; items: Item[] }[], moving: RenameTarget[], undo: boolean) {
  hideNotice('relocate');
  hideNotice('relocate-undo');
  hideNotice('relocate-error');
  const rows: Row[] = [];
  let later: ReturnType<typeof relocateLater> = null;
  try {
    for (const { folder, items } of moves) {
      const written = await write(harness, items, folder);
      rows.push(...written);
      // UI-47B: the rows only an open profile kept out can wait for it to close; the others are as they were told
      later ??= relocateLater(harness, folder, written, moving);
    }
  } catch (error) {
    // after some moves the notice of what they did takes 'relocate', so the error has its own
    tell(rows.length ? 'relocate-error' : 'relocate', 'warn', failureOf(error));
  }
  if (rows.length) told(harness, rows, moving, later, undo);
  reread(harness, moving);
}

const titleOf = (moving: RenameTarget[], id: string) => moving.find((t) => t.chatId === id)?.title ?? id;

/** The way back for these rows, or undefined when none of them has one. */
function undoOf(harness: 'claude' | 'codex', rows: Row[], moving: RenameTarget[], after: () => void) {
  const back = undoMoves(rows);
  if (!back.length) return undefined;
  return { label: 'Undo', run: () => (after(), void move(harness, back, moving, false)) };
}

function told(harness: 'claude' | 'codex', rows: Row[], moving: RenameTarget[], later: ReturnType<typeof relocateLater>, undo: boolean) {
  const failed = rows.filter((r) => r.status !== 'done');
  const done = rows.length - failed.length;
  const notice = (id: string, kind: 'ok' | 'warn', text: string, action?: { label: string; run: () => void }) =>
    showNotice({ id, kind, text, action, dismiss: () => hideNotice(id) });
  const manual = undo ? byHand(rows).map((r) => titleOf(moving, r.chatId)) : [];
  const said = `${done} chat${done === 1 ? '' : 's'} relocated.${manual.length ? ` No Undo for ${manual.join(', ')}: relocate back by hand.` : ''}`;
  const back = undo ? undoOf(harness, rows, moving, () => hideNotice('relocate-undo')) : undefined;
  if (!failed.length) return notice('relocate', 'ok', said, back);
  const wait = later ? { label: later.label, run: () => (hideNotice('relocate'), void later.run()) } : undefined;
  const why = failed.map((r) => `${titleOf(moving, r.chatId)}: ${reasonText(r.reason)}`).join(' · ');
  // a notice has one button: when waiting takes it, Undo has a notice of its own
  if (wait && back) notice('relocate-undo', 'ok', said, back);
  notice('relocate', 'warn', `${done} relocated. ${why}`, wait ?? back);
}

// a queued relocate that ran offers the same way back
endedAction.of = (entry: QueueEntry) => {
  const rows = entry.relocate?.rows;
  if (!rows) return undefined;
  const harness = entry.profiles[0]?.harness === 'codex' ? 'codex' : 'claude';
  const moving = rows.map((r) => ({ profileId: r.profileId, chatId: r.chatId, title: entry.title.replace(/^Relocate /, '') }));
  return undoOf(harness, rows, moving, () => void dismissEntry(entry.id));
};

const apply = ({ harness, moving, folder }: Ask) => {
  relocateFor.value = null;
  return move(harness, [{ folder, items: moving.map(({ profileId, chatId }) => ({ profileId, chatId })) }], moving, true);
};

export function RelocateDialog() {
  const ask = relocateFor.value;
  if (!ask) return null;
  const close = () => (relocateFor.value = null);
  const one = ask.moving.length === 1;
  return (
    <Dialog
      title="Relocate chats"
      onClose={close}
      actions={
        <>
          {/* Cancel is the default: it has the focus */}
          <button type="button" class="btn" autofocus onClick={close}>
            Cancel
          </button>
          <button type="button" class="btn pri" onClick={() => void apply(ask)}>
            Relocate
          </button>
        </>
      }
    >
      <p>{one ? ask.moving[0].title : `${ask.moving.length} chats`}</p>
      {confirmLines(ask.harness, ask.folder, ask.profiles, ask.stays).map((line) => (
        <p key={line}>{line}</p>
      ))}
      {ask.left && <p>{ask.left}</p>}
    </Dialog>
  );
}
