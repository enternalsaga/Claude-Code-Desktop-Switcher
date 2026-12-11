// The Codex and Antigravity profiles of the shell, and starting one.
import { call, type HarnessProfilesResult } from '../../../bridge';
import { failureNotice } from '../../../shell/notices/profileNotices';
import { hideNotice, profiles, showNotice, type Harness, type ShellProfile } from '../../../shell/store';
import { busy } from '../../profile/actions';

type Other = Exclude<Harness, 'claude'>;

async function list(harness: Other): Promise<ShellProfile[]> {
  const { profiles: found }: HarnessProfilesResult = await call(`${harness}.profiles`);
  return found.map((p) => ({ key: `${harness}|${p.id}`, id: p.id, harness, name: p.name, isOriginal: p.isOriginal, running: p.running, quota: p.quota, can: p.can, signedIn: p.signedIn, account: p.account }));
}

/** A harness that cannot be listed is left out with a notice; the others and Claude stay. */
export async function harnessProfiles(): Promise<ShellProfile[]> {
  const read = await Promise.all((['codex', 'agy'] as const).map((harness) =>
    list(harness).catch((error) => {
      failureNotice(`list-${harness}`, error);
      return [] as ShellProfile[];
    })));
  return read.flat();
}

function setBusy(key: string, doing: string | null) {
  const next = { ...busy.value };
  if (doing) next[key] = doing;
  else delete next[key];
  busy.value = next;
}

// the process appears a moment after the call returns
async function follow(p: ShellProfile, harness: Other) {
  for (let i = 0; i < 10; i++) {
    const now = (await list(harness)).find((x) => x.key === p.key);
    if (now) profiles.value = profiles.value.map((x) => (x.key === p.key ? now : x));
    if (now?.running) return;
    await new Promise((ok) => setTimeout(ok, 1000));
  }
}

export async function launchHarness(p: ShellProfile) {
  const harness = p.harness as Other;
  if (busy.value[p.key]) return;
  const id = `run-${p.key}`;
  hideNotice(id);
  setBusy(p.key, p.running ? 'Switching…' : 'Starting…');
  try {
    const result = await call(`${harness}.launch`, { profileId: p.id });
    if (result.status === 'failed') showNotice({ id, kind: 'warn', text: result.reason ?? `${p.name} could not be started.`, dismiss: () => hideNotice(id) });
    else if (result.status === 'started') {
      setBusy(p.key, 'Starting…');
      await follow(p, harness).catch(() => {});
    }
  } catch (error) {
    failureNotice(id, error);
  } finally {
    setBusy(p.key, null);
  }
}
