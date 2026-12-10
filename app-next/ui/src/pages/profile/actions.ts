// Launch / Switch to, quit, restart and open folder of a Claude profile.
import { signal } from '@preact/signals';
import { call, type ProfileRunResult } from '../../bridge';
import { failureNotice, watchStart } from '../../shell/notices/profileNotices';
import { hideNotice, profiles, showNotice, type ShellProfile } from '../../shell/store';

/** What each busy profile (by key) is doing; its actions are off meanwhile. */
export const busy = signal<Record<string, string>>({});

function setBusy(key: string, doing: string | null) {
  const next = { ...busy.value };
  if (doing) next[key] = doing;
  else delete next[key];
  busy.value = next;
}

/** The run dot follows the lockfile, which appears and goes a moment after the call returns. */
async function follow(p: ShellProfile, running: boolean) {
  for (let i = 0; i < 10; i++) {
    const now = (await call('locks.who', { profileId: p.id })).holders.length > 0;
    profiles.value = profiles.value.map((x) => (x.key === p.key ? { ...x, running: now } : x));
    if (now === running) return;
    await new Promise((ok) => setTimeout(ok, 1000));
  }
}

type RunMethod = 'profile.launch' | 'profile.quit' | 'profile.restart' | 'profile.openFolder';

async function run(p: ShellProfile, method: RunMethod, doing: string): Promise<ProfileRunResult | null> {
  if (busy.value[p.key]) return null;
  const id = `run-${p.id}`;
  hideNotice(id);
  setBusy(p.key, doing);
  try {
    const result = await call(method, { profileId: p.id });
    if (result.status === 'failed') showNotice({ id, kind: 'warn', text: result.reason ?? `${p.name} could not be started.`, dismiss: () => hideNotice(id) });
    return result;
  } catch (error) {
    failureNotice(id, error);
    return null;
  } finally {
    setBusy(p.key, null);
  }
}

export async function launch(p: ShellProfile) {
  const result = await run(p, 'profile.launch', p.running ? 'Switching…' : 'Starting…');
  if (result?.status !== 'started') return;
  void watchStart(p);
  await follow(p, true).catch(() => {});
}

export async function quit(p: ShellProfile) {
  const result = await run(p, 'profile.quit', 'Quitting…');
  if (result) await follow(p, result.status === 'failed').catch(() => {});
}

export async function restart(p: ShellProfile) {
  const result = await run(p, 'profile.restart', 'Restarting…');
  if (result?.status !== 'restarted') return;
  void watchStart(p);
  await follow(p, true).catch(() => {});
}

export const openFolder = (p: ShellProfile) => void run(p, 'profile.openFolder', 'Opening folder…');
