// Archive of Codex chats from the chat list (UI-42B): Codex's own, so the chat is hidden and nothing is freed.
import { signal } from '@preact/signals';
import type { RenameItem } from '../../../bridge';
import { call } from '../../../bridge';
import { Dialog } from '../../../components/Dialog';
import { tell } from '../../../dialogs/profile/store';
import { hideNotice } from '../../../shell/store';
import { scan } from '../../storage/store';
import type { RenameTarget } from '../rename';
import { reasonText } from './reasons';
import { failureOf, reread } from './renaming';

export const archiveFor = signal<(RenameTarget | RenameItem)[] | null>(null);

async function apply(targets: RenameTarget[]) {
  archiveFor.value = null;
  hideNotice('codexarchive');
  try {
    const items = targets.map(({ profileId, chatId }) => ({ profileId, chatId }));
    const { rows } = await call('codexChats.archive', { items });
    const done = new Set(rows.filter((r) => r.status === 'done').map((r) => `codex:${r.chatId}`));
    // the Storage page, if it was scanned, offers Unarchive on them at once
    if (scan.value) scan.value = { ...scan.value, sessions: scan.value.sessions.map((s) => (done.has(s.key) ? { ...s, archived: true } : s)) };
    const failed = rows.filter((r) => r.status !== 'done');
    const title = (id: string) => targets.find((t) => t.chatId === id)?.title ?? id;
    if (failed.length) tell('codexarchive', 'warn', `${done.size} archived. ${failed.map((r) => `${title(r.chatId)}: ${reasonText(r.reason)}`).join(' · ')}`);
    else tell('codexarchive', 'ok', `${done.size} chat${done.size === 1 ? '' : 's'} archived.`);
  } catch (error) {
    tell('codexarchive', 'warn', failureOf(error));
  }
  reread('codex', targets);
}

export function CodexArchiveDialog() {
  const targets = archiveFor.value as RenameTarget[] | null;
  if (!targets) return null;
  const close = () => (archiveFor.value = null);
  const one = targets.length === 1;
  return (
    <Dialog
      title="Archive chats"
      onClose={close}
      actions={
        <>
          {/* Cancel is the default: it has the focus */}
          <button type="button" class="btn" autofocus onClick={close}>
            Cancel
          </button>
          <button type="button" class="btn pri" onClick={() => void apply(targets)}>
            Archive
          </button>
        </>
      }
    >
      <p>{one ? targets[0].title : `${targets.length} chats`}</p>
      <p>{`Hides the ${one ? 'chat' : 'chats'} in Codex and here. Frees no space. Undo with Unarchive on the Storage page.`}</p>
    </Dialog>
  );
}
