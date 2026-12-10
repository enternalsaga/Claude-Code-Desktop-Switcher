// The state of the shell. Pages draw from these signals at once; reads from the host refresh them behind.
import { signal } from '@preact/signals';
import { BridgeFailure, call, type ProfileQuota } from '../bridge';
import { harnessProfiles } from '../pages/chats/harness/profiles';
import { statusText } from './statusText';

export type Harness = 'claude' | 'codex' | 'agy';
export type Page = 'chats' | 'drive' | 'storage' | 'settings';

/** What the shell needs of a profile. The binding to the host is only in refresh() below. */
export interface ShellProfile {
  key: string;
  /** The profile id of its harness. */
  id: string;
  harness: Harness;
  name: string;
  isOriginal: boolean;
  running: boolean;
  quota: ProfileQuota | null;
}

export interface Notice {
  id: string;
  kind: 'info' | 'warn' | 'ok';
  text: string;
  action?: { label: string; run: () => void };
  /** Left out when the notice stands as long as its cause does. */
  dismiss?: () => void;
}

export const harnesses: { id: Harness; label: string }[] = [
  { id: 'claude', label: 'Claude' },
  { id: 'codex', label: 'Codex' },
  { id: 'agy', label: 'Antigravity' },
];

export const page = signal<Page>('chats');
export const rail = signal(false);
export const profiles = signal<ShellProfile[]>([]);
export const selected = signal('claude|Default');
export const loadedAt = signal<Date | null>(null);
export const loading = signal(false);
/** Other lanes add and remove their notices by id. */
export const notices = signal<Notice[]>([]);

export function showNotice(notice: Notice) {
  notices.value = [...notices.value.filter((n) => n.id !== notice.id), notice];
}

export function hideNotice(id: string) {
  if (notices.value.some((n) => n.id === id)) notices.value = notices.value.filter((n) => n.id !== id);
}

function report(error: unknown) {
  const text = error instanceof BridgeFailure ? statusText(error.code, { message: error.message }).text : String(error);
  showNotice({ id: 'load', kind: 'warn', text, dismiss: () => hideNotice('load') });
}

/** The old switcher can start or stop at any time: asked again at each refresh and when the window gets the focus. */
export async function checkWrites() {
  try {
    const { writesBlocked } = await call('app.info');
    if (writesBlocked) showNotice({ id: 'writes', kind: 'warn', text: statusText('old-switcher-running').text });
    else hideNotice('writes');
  } catch (error) {
    report(error);
  }
}

async function isRunning(profileId: string) {
  return (await call('locks.who', { profileId })).holders.length > 0;
}

let latest = 0;

export async function refresh() {
  const run = ++latest;
  loading.value = true;
  void checkWrites();
  try {
    const start = performance.now();
    const known = new Map(profiles.value.map((p) => [p.key, p.running]));
    const [found, { quotas }] = await Promise.all([call('profiles.list'), call('quota.all')]);
    const list = found.map((p) => {
      const key = `claude|${p.id}`;
      return { id: p.id, key, harness: 'claude' as const, name: p.name, isOriginal: p.isDefault, running: known.get(key) ?? false, quota: quotas.find((q) => q.profileId === p.id) ?? null };
    });
    if (run !== latest) return;
    // the other harnesses keep what was read before until their new list is there
    const before = profiles.value.filter((p) => p.harness !== 'claude');
    profiles.value = [...list, ...before];
    loadedAt.value = new Date();
    hideNotice('load');
    // the list is on screen before the run dots: asking who holds each profile takes longer, and so do the other harnesses
    const [running, others] = await Promise.all([Promise.all(list.map((p) => isRunning(p.id))), harnessProfiles()]);
    if (run !== latest) return;
    profiles.value = [...list.map((p, i) => ({ ...p, running: running[i] })), ...others];
    await rendered(list.length, performance.now() - start);
  } catch (error) {
    report(error);
  } finally {
    if (run === latest) loading.value = false;
  }
}

let reported = false;

/** Once per page load: the host prints the start time, and tools/measure.mjs waits for the marker on #chats. */
async function rendered(rows: number, renderMs: number) {
  if (reported) return;
  reported = true;
  const { sinceStartMs } = await call('ui.rendered', { rows, renderMs });
  const list = document.getElementById('chats');
  if (list) list.dataset.stats = JSON.stringify({ rows, renderMs, sinceStartMs });
}
