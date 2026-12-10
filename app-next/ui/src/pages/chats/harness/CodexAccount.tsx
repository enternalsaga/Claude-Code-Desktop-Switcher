// Codex add account (a name, then "codex login" in its own window) and shortcuts. Antigravity has neither.
import { signal } from '@preact/signals';
import { useState } from 'preact/hooks';
import { call } from '../../../bridge';
import { Dialog } from '../../../components/Dialog';
import { Refusal } from '../../../dialogs/profile/ProfileDialogs';
import { failureText, tell } from '../../../dialogs/profile/store';
import { hideNotice, refresh, selected, type ShellProfile } from '../../../shell/store';

export const codexAdding = signal(false);

export async function addCodexShortcuts(p: ShellProfile) {
  const id = `shortcuts-${p.key}`;
  hideNotice(id);
  try {
    const result = await call('codex.shortcuts', { profileId: p.id });
    if (result.status === 'done') tell(id, 'ok', `Added 'Codex - ${p.name}' to the desktop and Start menu.`);
    else tell(id, 'warn', result.reason ?? 'Could not create the shortcut.');
  } catch (error) {
    tell(id, 'warn', failureText(error));
  }
}

export function CodexAddDialog() {
  const [name, setName] = useState('');
  const [working, setWorking] = useState(false);
  const [error, setError] = useState('');
  // closing while the sign-in runs does not stop it: the notice then says how it ended
  const close = () => (codexAdding.value = false);

  const add = async () => {
    const wanted = name.trim();
    if (!wanted || working) return;
    setWorking(true);
    setError('');
    try {
      const r = await call('codex.addAccount', { name: wanted });
      if (r.status === 'busy') setError('Another Codex sign-in is already running. Finish it first.');
      else if (r.status === 'failed') setError(r.reason ?? 'Could not add the account.');
      else {
        if (r.status === 'cancelled') tell('codex-add', 'info', 'The sign-in did not finish, so no account was added.');
        else {
          await refresh();
          selected.value = `codex|${wanted}`;
          tell('codex-add', 'ok', `Added the Codex account '${wanted}'.`);
        }
        return close();
      }
    } catch (e) {
      setError(failureText(e));
    }
    setWorking(false);
  };

  return (
    <Dialog
      title="Add Codex account"
      onClose={close}
      actions={
        <>
          <button type="button" class="btn" onClick={close}>
            {working ? 'Close' : 'Cancel'}
          </button>
          <button type="button" class="btn pri" aria-disabled={working || !name.trim() || undefined} onClick={() => void add()}>
            Sign in
          </button>
        </>
      }
    >
      {error && <Refusal text={error} />}
      <form
        onSubmit={(e) => {
          e.preventDefault();
          void add();
        }}
      >
        <label class="fld">
          <span>Name for the new Codex account. A sign-in window opens next.</span>
          <input type="text" value={name} maxLength={40} autofocus disabled={working} onInput={(e) => setName(e.currentTarget.value)} />
        </label>
      </form>
      {working && <p role="status">Follow the sign-in steps, then come back here.</p>}
    </Dialog>
  );
}
