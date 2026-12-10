// What the profile commands do, and which of their dialogs is open.
import { signal } from '@preact/signals';
import { BridgeFailure, call } from '../../bridge';
import { statusText } from '../../shell/statusText';
import { checkWrites, hideNotice, refresh, selected, showNotice, type ShellProfile } from '../../shell/store';

export type ProfileDialog = { kind: 'add' } | { kind: 'rename' | 'delete'; profile: ShellProfile };

export const profileDialog = signal<ProfileDialog | null>(null);

export const addAccount = () => (profileDialog.value ??= { kind: 'add' });
export const renameProfile = (profile: ShellProfile) => (profileDialog.value = { kind: 'rename', profile });
export const deleteProfile = (profile: ShellProfile) => (profileDialog.value = { kind: 'delete', profile });

/** The text of a failed call. A refusal because the old switcher runs also brings up its notice. */
export function failureText(error: unknown) {
  if (!(error instanceof BridgeFailure)) return String(error);
  if (error.code === 'old-switcher-running') void checkWrites();
  return statusText(error.code, { message: error.message }).text;
}

export function tell(id: string, kind: 'info' | 'warn' | 'ok', text: string) {
  showNotice({ id, kind, text, dismiss: () => hideNotice(id) });
}

/** The list again, with this profile shown. */
export async function show(id: string) {
  await refresh();
  selected.value = `claude|${id}`;
}

export async function addShortcuts(p: ShellProfile) {
  const id = `shortcuts-${p.id}`;
  hideNotice(id);
  try {
    const result = await call('profile.shortcuts', { profileId: p.id });
    if (result.status === 'done') tell(id, 'ok', `Added 'Claude - ${p.name}' to the desktop and Start menu.`);
    else tell(id, 'warn', result.reason ?? 'Could not create the shortcut.');
  } catch (error) {
    tell(id, 'warn', failureText(error));
  }
}
