// UI-47: chats whose folder was not found are pointed at the right one. A folder picker, then a confirmation that names the
// folder and the profiles written to, then the write; the result is told per chat.
import { signal } from '@preact/signals';
import { call } from '../../../bridge';
import { Dialog } from '../../../components/Dialog';
import { tell } from '../../../dialogs/profile/store';
import { queueProfiles, runWhenClosed } from '../../../shell/queue';
import { offerLabel } from '../../../shell/queuePlan';
import { hideNotice, showNotice } from '../../../shell/store';
import { allId, listOf, type Harness } from '../all';
import type { RenameTarget } from '../rename';
import { folderGone, leftOut, movable, relocateBlock } from '../relocate';
import { stateOf } from '../store';
import { reasonText } from './reasons';
import { failureOf, reread } from './renaming';

interface Ask {
  harness: 'claude' | 'codex';
  moving: RenameTarget[];
  folder: string;
  profiles: string[];
  left: string;
}

export const relocateFor = signal<Ask | null>(null);

/** Whether the folder of the chat's group was not found, by the list of its profile or else the merged one. */
export const goneOf = (harness: Harness) => (t: RenameTarget) =>
  folderGone(stateOf(listOf(harness, t.profileId)).data, t.chatId) || folderGone(stateOf(allId(harness)).data, t.chatId, t.profileId);

/** Why these chats cannot be relocated, or "". */
export const blockOf = (harness: Harness, targets: RenameTarget[]) => relocateBlock(harness, targets, goneOf(harness));

/** The picker (none when the folder is given, as a drop does), then the confirmation. Chats whose folder exists are left out;
 * the confirmation says how many. */
export async function startRelocate(harness: Harness, targets: RenameTarget[], folder?: string) {
  if (harness === 'agy' || blockOf(harness, targets)) return;
  const moving = movable(targets, goneOf(harness));
  hideNotice('relocate');
  try {
    const path = folder ?? (await call('dialog.pickFolder', { title: 'Choose the folder these chats belong in', initial: null })).path;
    if (!path) return;
    const { profiles } = harness === 'claude'
      ? await call('chats.relocate.profiles', { items: moving.map(({ profileId, chatId }) => ({ profileId, chatId })) })
      : { profiles: [] };
    relocateFor.value = { harness, moving, folder: path, profiles: profiles.map((p) => p.name), left: leftOut(targets, moving) };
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

async function apply({ harness, moving, folder }: Ask) {
  relocateFor.value = null;
  hideNotice('relocate');
  try {
    const items = moving.map(({ profileId, chatId }) => ({ profileId, chatId }));
    const { rows } = harness === 'claude' ? await call('chats.relocate', { items, folder }) : await call('codexChats.relocate', { items, folder });
    const failed = rows.filter((r) => r.status !== 'done');
    const title = (id: string) => moving.find((t) => t.chatId === id)?.title ?? id;
    const done = rows.length - failed.length;
    // UI-47B: the rows only an open profile kept out can wait for it to close; the others are as they were told
    const later = relocateLater(harness, folder, rows, moving);
    const action = later ? { label: later.label, run: () => (hideNotice('relocate'), void later.run()) } : undefined;
    if (failed.length) showNotice({ id: 'relocate', kind: 'warn', action, dismiss: () => hideNotice('relocate'),
      text: `${done} relocated. ${failed.map((r) => `${title(r.chatId)}: ${reasonText(r.reason)}`).join(' · ')}` });
    else tell('relocate', 'ok', `${done} chat${done === 1 ? '' : 's'} relocated.`);
  } catch (error) {
    tell('relocate', 'warn', failureOf(error));
  }
  reread(harness, moving);
}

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
      <p>{`Their folder becomes ${ask.folder}`}</p>
      <p>
        {ask.harness === 'claude'
          ? `Changes the chat record in ${ask.profiles.join(', ')}; each profile has to be closed. The transcript stays where it is.`
          : 'Asks Codex to use that folder; the Codex profile has to be closed. The chat file stays as it is.'}
      </p>
      {ask.left && <p>{ask.left}</p>}
    </Dialog>
  );
}
