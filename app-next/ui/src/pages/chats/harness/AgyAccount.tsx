// Antigravity add account (a name, then the sign-in inside the app) and shortcuts.
import { signal } from '@preact/signals';
import { useState } from 'preact/hooks';
import { call } from '../../../bridge';
import { Dialog } from '../../../components/Dialog';
import { Refusal } from '../../../dialogs/profile/ProfileDialogs';
import { failureText, tell } from '../../../dialogs/profile/store';
import { hideNotice, refresh, selected, showNotice, type ShellProfile } from '../../../shell/store';

export const agyAdding = signal(false);

export async function addAgyShortcuts(p: ShellProfile) {
  const id = `shortcuts-${p.key}`;
  hideNotice(id);
  try {
    const result = await call('agy.shortcuts', { profileId: p.id });
    if (result.status === 'done') tell(id, 'ok', `Added a shortcut for '${p.name}' to the desktop and Start menu.`);
    else tell(id, 'warn', result.reason ?? 'Could not create the shortcut.');
  } catch (error) {
    tell(id, 'warn', failureText(error));
  }
}

export function AgyAddDialog() {
  const [name, setName] = useState('');
  const [working, setWorking] = useState(false);
  const [error, setError] = useState('');
  const close = () => (agyAdding.value = false);

  const add = async () => {
    const wanted = name.trim();
    if (!wanted || working) return;
    setWorking(true);
    setError('');
    try {
      const r = await call('agy.addAccount', { name: wanted });
      if (r.status === 'busy') setError('Another Antigravity account is being added. Try again.');
      else if (r.status !== 'started') setError(r.reason ?? 'Could not add the account.');
      else {
        await refresh();
        selected.value = `agy|${wanted}`;
        showNotice({ id: 'agy-add', kind: 'ok', needsAction: true, dismiss: () => hideNotice('agy-add'),
          text: `Added '${wanted}'. Sign in inside the Antigravity window that opens.` });
        close();
      }
    } catch (e) {
      setError(failureText(e));
    } finally {
      setWorking(false);
    }
  };

  return (
    <Dialog
      title="Add Antigravity account"
      onClose={close}
      actions={
        <>
          <button type="button" class="btn" onClick={close}>
            Cancel
          </button>
          <button type="button" class="btn pri" aria-disabled={working || !name.trim() || undefined} onClick={() => void add()}>
            Add and sign in
          </button>
        </>
      }
    >
      {error && <Refusal text={error} retry={() => void add()} />}
      <form
        onSubmit={(e) => {
          e.preventDefault();
          void add();
        }}
      >
        <label class="fld">
          <span>Name for the new Antigravity account.</span>
          <input type="text" value={name} maxLength={40} autofocus disabled={working} onInput={(e) => setName(e.currentTarget.value)} />
        </label>
      </form>
      <p>
        You sign in inside the Antigravity window that opens. The sign-in opens a browser window that stays open, which you can close when you are done. Updates
        are shared with your main Antigravity.
      </p>
    </Dialog>
  );
}
