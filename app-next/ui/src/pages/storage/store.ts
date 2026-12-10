// The Storage page's state, kept for as long as the window is open. Nothing is measured until Scan.
import { signal } from '@preact/signals';
import { BridgeFailure, call, runJob, type StorageArchivedView, type StorageRow, type StorageView } from '../../bridge';
import { statusText } from '../../shell/statusText';

export const scan = signal<StorageView | undefined>(undefined);
export const progress = signal<{ done: number; total: number; text: string } | undefined>(undefined);
export const scanning = signal(false);
export const archived = signal<StorageArchivedView | undefined>(undefined);
export const readingArchived = signal(false);
export const showArchived = signal(false);
/** Where Archive would put sessions; undefined until asked, null when none is chosen. */
export const target = signal<string | null | undefined>(undefined);
export const problem = signal('');
/** Keys of the ticked sessions. */
export const ticked = signal<Set<string>>(new Set());
/** "Include anyway": recent sessions can be ticked too. */
export const includeRecent = signal(false);

export const tickable = (row: StorageRow) => row.state === 'idle' || (row.state === 'recent' && includeRecent.value);

const failureText = (error: unknown) =>
  error instanceof BridgeFailure ? (error.code === 'invalid' ? error.message : statusText(error.code, { message: error.message }).text) : String(error);

// a tick stays only while its session is listed and may be ticked
function keepTicks() {
  const open = new Set((scan.value?.sessions ?? []).filter(tickable).map((r) => r.key));
  ticked.value = new Set([...ticked.value].filter((k) => open.has(k)));
}

export function toggle(row: StorageRow) {
  if (!tickable(row)) return;
  const next = new Set(ticked.value);
  if (!next.delete(row.key)) next.add(row.key);
  ticked.value = next;
}

export function toggleInclude() {
  includeRecent.value = !includeRecent.value;
  keepTicks();
}

export async function loadTarget() {
  try {
    target.value = (await call('storage.target')).text;
  } catch (error) {
    problem.value = failureText(error);
  }
}

let stopScan: (() => void) | undefined;

export async function startScan() {
  if (scanning.value) return;
  scanning.value = true;
  problem.value = '';
  progress.value = undefined;
  try {
    const job = runJob('storage.scan', undefined, (p) => (progress.value = p));
    stopScan = job.cancel;
    scan.value = await job.result;
    keepTicks();
  } catch (error) {
    problem.value = failureText(error);
  } finally {
    scanning.value = false;
    stopScan = undefined;
    progress.value = undefined;
  }
}

export const cancelScan = () => stopScan?.();

export async function loadArchived() {
  if (readingArchived.value) return;
  readingArchived.value = true;
  problem.value = '';
  try {
    archived.value = await runJob('storage.archived', undefined).result;
  } catch (error) {
    problem.value = failureText(error);
  } finally {
    readingArchived.value = false;
  }
}

export function show(archivedView: boolean) {
  showArchived.value = archivedView;
  if (archivedView) void loadArchived();
}
