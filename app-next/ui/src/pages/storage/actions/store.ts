// What the buttons of the Storage page do: plan (reads only), confirm, apply, show what happened.
import { signal } from '@preact/signals';
import { BridgeFailure, call, runJob, type StorageApplyView, type StorageArchivedRow, type StoragePlanView, type StorageTargetOptions } from '../../../bridge';
import { statusText } from '../../../shell/statusText';
import { archived, includeRecent, loadArchived, problem, scan, startScan, target, ticked } from '../store';

export type LiveAction = 'archive' | 'delete' | 'trim' | 'summarize' | 'clear';
export type ArchivedAction = 'restore' | 'delete-archive';

type Phase =
  | { kind: 'busy'; text: string; done: number; total: number; stop?: () => void }
  /** list: the confirmation shows its rows one by one. */
  | { kind: 'confirm'; plan: StoragePlanView; run: () => void; list?: boolean }
  | { kind: 'results'; title: string; view: StorageApplyView }
  | { kind: 'target'; options: StorageTargetOptions; error: string; then?: () => void };

export const phase = signal<Phase | undefined>(undefined);
export const notice = signal('');
/** The selected row of the Archived list. */
export const selected = signal<StorageArchivedRow | undefined>(undefined);

export const rowId = (r: StorageArchivedRow) => `${r.source}/${r.key}/${r.archivedAt}`;

const failureText = (error: unknown) =>
  error instanceof BridgeFailure ? (error.code === 'invalid' ? error.message : statusText(error.code, { message: error.message }).text) : String(error);

export const dismiss = () => (phase.value = undefined);

function fail(error: unknown) {
  phase.value = undefined;
  problem.value = failureText(error);
}

function busy(text: string, stop?: () => void) {
  phase.value = { kind: 'busy', text, done: 0, total: 0, stop };
}

function step(p: { done: number; total: number; text: string }) {
  const now = phase.value;
  if (now?.kind === 'busy') phase.value = { ...now, done: p.done, total: p.total, text: p.text };
}

export async function planLive(action: LiveAction) {
  const keys = [...ticked.value];
  if (!keys.length || phase.value?.kind === 'busy') return;
  const params = { action, keys, include: includeRecent.value ? keys : [] };
  problem.value = '';
  notice.value = '';
  try {
    let stopped = false;
    const job = runJob('storage.plan', params, step);
    busy('Checking the sessions…', () => {
      stopped = true;
      job.cancel();
      dismiss();
    });
    const plan = await job.result.catch((error) => {
      if (stopped) return undefined;
      throw error;
    });
    if (!plan || stopped) return;
    if (plan.needsTarget) return void chooseTarget(() => void planLive(action));
    phase.value = { kind: 'confirm', plan, run: () => void applyLive(plan.title, params), list: action === 'clear' };
  } catch (error) {
    fail(error);
  }
}

async function applyLive(title: string, params: { action: LiveAction; keys: string[]; include: string[] }) {
  try {
    const job = runJob('storage.apply', params, step);
    busy('Working…', job.cancel);
    const view = await job.result;
    const done = new Set(view.results.filter((r) => r.status === 'done').map((r) => r.key));
    if (params.action === 'archive' || params.action === 'delete') {
      // gone from this computer; the sizes of the profiles are as of the scan
      const now = scan.value;
      if (now) scan.value = { ...now, sessions: now.sessions.filter((s) => !done.has(s.key)) };
      ticked.value = new Set([...ticked.value].filter((k) => !done.has(k)));
    }
    const rescan = params.action === 'clear';
    finished(title, view, rescan);
    // the cleared chats are still listed, with new sizes
    if (rescan) await startScan();
  } catch (error) {
    fail(error);
  }
}

function finished(title: string, view: StorageApplyView, rescanning = false) {
  const count = (status: string) => view.results.filter((r) => r.status === status).length;
  notice.value = `${count('done')} done, ${count('skipped')} skipped, ${count('failed')} failed.${view.cancelled ? ' Stopped before the end.' : rescanning ? '' : ' Scan again to refresh the sizes.'}`;
  phase.value = { kind: 'results', title: `${title}: result`, view };
}

export async function planArchived(action: ArchivedAction) {
  const row = selected.value;
  if (!row || phase.value?.kind === 'busy') return;
  const params = { action, source: row.source, key: row.key, archivedAt: row.archivedAt };
  problem.value = '';
  notice.value = '';
  try {
    busy('Reading the archive…');
    const plan = await runJob('storage.archived.plan', params).result;
    phase.value = { kind: 'confirm', plan, run: () => void applyArchived(plan.title, params) };
  } catch (error) {
    fail(error);
  }
}

async function applyArchived(title: string, params: { action: ArchivedAction; source: string; key: string; archivedAt: string }) {
  try {
    const job = runJob('storage.archived.apply', params, step);
    busy(params.action === 'restore' ? 'Restoring…' : 'Deleting the archive…', job.cancel);
    const view = await job.result;
    finished(title, view);
    selected.value = undefined;
    if (archived.value) await loadArchived();
  } catch (error) {
    fail(error);
  }
}

export async function openSummary() {
  const row = selected.value;
  if (!row) return;
  try {
    const { opened } = await call('storage.summary.open', { source: row.source, key: row.key, archivedAt: row.archivedAt });
    notice.value = opened ? '' : 'This archive has no summary.';
  } catch (error) {
    fail(error);
  }
}

export async function chooseTarget(then?: () => void) {
  try {
    phase.value = { kind: 'target', options: await call('storage.target.options'), error: '', then };
  } catch (error) {
    fail(error);
  }
}

/** Windows' folder dialog; undefined when cancelled. */
export async function browseFolder(initial: string) {
  try {
    return (await call('dialog.pickFolder', { title: 'Archive folder', initial })).path ?? undefined;
  } catch (error) {
    fail(error);
  }
}

export async function saveTarget(kind: 'local' | 'drive', path: string) {
  const now = phase.value;
  if (now?.kind !== 'target') return;
  try {
    target.value = (await call('storage.target.set', { kind, path })).text;
    phase.value = undefined;
    if (now.then) now.then();
    else if (archived.value) await loadArchived();
  } catch (error) {
    phase.value = { ...now, error: failureText(error) };
  }
}
