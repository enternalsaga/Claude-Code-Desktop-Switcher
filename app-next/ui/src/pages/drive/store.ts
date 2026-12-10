// What was read of Drive, kept for as long as the window is open: for the Drive page, the chats list and the sidebar badge.
import { signal } from '@preact/signals';
import { BridgeFailure, call, runJob, type DriveRow, type DriveView, type SyncStatusView } from '../../bridge';
import { statusText } from '../../shell/statusText';

export const status = signal<SyncStatusView | undefined>(undefined);
export const drive = signal<DriveView | undefined>(undefined);
export const reading = signal(false);
export const problem = signal('');
/** Chat keys of the selected rows. */
export const picked = signal<Set<string>>(new Set());
/** Project keys of the closed groups, and the column the rows are sorted by: both for as long as the window is open. */
export const closed = signal<Set<string>>(new Set());
export const sort = signal<string | undefined>(undefined);

const known: Record<string, string> = {
  'wrong-passphrase': 'That passphrase does not open this sync folder.',
  'sync-key-missing': 'The key of this sync folder is not saved on this computer: set Drive sync up again.',
};

/** What a failed Drive call says to the user. */
export function failureText(error: unknown): string {
  if (!(error instanceof BridgeFailure)) return String(error);
  if (error.code !== 'invalid') return statusText(error.code, { message: error.message }).text;
  const code = error.message.split(':')[0];
  // "sync-not-set-up: the sync folder was not found (...)." reads without its code
  return known[code] ?? error.message.replace(/^[a-z-]+: /, '').replace(/^./, (c) => c.toUpperCase());
}

export const needsAction = (row: DriveRow) => row.status === 'DriveNewer' || row.status === 'Diverged';

export async function loadStatus() {
  try {
    status.value = await call('sync.status');
  } catch (error) {
    problem.value = failureText(error);
  }
}

export async function refreshDrive() {
  if (reading.value) return;
  reading.value = true;
  problem.value = '';
  try {
    await loadStatus();
    if (status.value?.state !== 'ready') return;
    const view = await runJob('sync.refresh', undefined).result;
    drive.value = view;
    const keys = new Set(view.rows.map((r) => r.chatKey));
    picked.value = new Set([...picked.value].filter((k) => keys.has(k)));
  } catch (error) {
    problem.value = failureText(error);
  } finally {
    reading.value = false;
  }
}
