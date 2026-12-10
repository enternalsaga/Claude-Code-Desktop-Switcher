// The two notices of a profile (sc11): Claude was updated and profiles were opened again, and a start that opened no window.
import { signal } from '@preact/signals';
import { BridgeFailure, call, runJob, type ProfilesUpdates } from '../../bridge';
import { statusText } from '../statusText';
import { checkWrites, hideNotice, profiles, showNotice, type ShellProfile } from '../store';

/** The profiles (by id) a background check found stuck; only for these "Stop stuck processes" can be used. */
export const stuck = signal<ReadonlySet<string>>(new Set());

const stuckId = (id: string) => `stuck-${id}`;

function mark(id: string, on: boolean) {
  const next = new Set(stuck.value);
  if (on) next.add(id);
  else next.delete(id);
  stuck.value = next;
}

export function failureNotice(id: string, error: unknown) {
  // the strip already says so, and stays as long as the old switcher runs
  if (error instanceof BridgeFailure && error.code === 'old-switcher-running') return void checkWrites();
  const text = error instanceof BridgeFailure ? statusText(error.code, { message: error.message }).text : String(error);
  showNotice({ id, kind: 'warn', text, dismiss: () => hideNotice(id) });
}

export async function stopStuck(p: ShellProfile) {
  const id = stuckId(p.id);
  try {
    const { stopped, failed } = await call('profile.stopStuck', { profileId: p.id });
    mark(p.id, failed > 0);
    const text = failed
      ? `Could not stop ${failed} of the stuck processes of ${p.name}.`
      : `Stopped ${stopped} stuck ${stopped === 1 ? 'process' : 'processes'} of ${p.name}.`;
    showNotice({ id, kind: failed ? 'warn' : 'ok', text, dismiss: () => hideNotice(id) });
  } catch (error) {
    failureNotice(id, error);
  }
}

/** Right after a start only: a profile in the tray has no window either. The check waits up to 10 s in a job. */
export async function watchStart(p: ShellProfile) {
  mark(p.id, false);
  hideNotice(stuckId(p.id));
  try {
    const result = await runJob('profile.stuck', { profileId: p.id }).result;
    if (!result.stuck) return;
    mark(p.id, true);
    showNotice({
      id: stuckId(p.id),
      kind: 'warn',
      text: `${p.name} started but opened no window.`,
      action: { label: 'Stop stuck processes', run: () => void stopStuck(p) },
      dismiss: () => hideNotice(stuckId(p.id)),
    });
  } catch {
    // no answer is not "stuck": nothing is offered on a guess
  }
}

let versions: ProfilesUpdates | null = null;
let reopened: string[] = [];

function showUpdate() {
  const change = versions?.from ? ` (${versions.from} → ${versions.to})` : '';
  const count = reopened.length ? ` · ${reopened.length} ${reopened.length === 1 ? 'profile' : 'profiles'} reopened` : '';
  showNotice({ id: 'updated', kind: 'info', text: `Claude was updated${change}${count}`, dismiss: () => hideNotice('updated') });
}

async function poll() {
  // the host does nothing while the old switcher runs, and nothing before the profile list is there
  if (!profiles.value.length) return;
  try {
    const found = await call('profiles.updates');
    if (found.from) versions = found;
    if (!found.from && !found.reopened.length) return;
    reopened = [...new Set([...reopened, ...found.reopened])];
    showUpdate();
  } catch {
    // asked again in 30 s
  }
}

let timer: number | undefined;

/** The host throttles itself to one pass in 30 s. */
export function startUpdatePoll() {
  if (timer !== undefined) return;
  timer = window.setInterval(() => void poll(), 30_000);
  window.setTimeout(() => void poll(), 2_000);
}
