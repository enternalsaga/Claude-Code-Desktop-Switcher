// The Settings dialog, read only for now: what the app and the old switcher have set. The write half comes with UI-8.
import { useEffect, useState } from 'preact/hooks';
import { BridgeFailure, call, type SettingsView } from '../../bridge';
import { Dialog } from '../../components/Dialog';
import { statusText } from '../../shell/statusText';
import { settingsOpen } from './store';
import './settings.css';

const later = 'Available in a later version';

const drive = (s: SettingsView) => (s.driveKind === 'custom' ? s.drive : s.driveKind === 'google' ? `Google Drive folder “${s.drive}”` : 'Not set up');

const Switch = ({ label, on }: { label: string; on: boolean }) => (
  <label class="opt">
    <input type="checkbox" checked={on} disabled />
    <span>{label}</span>
  </label>
);

function Body({ s }: { s: SettingsView }) {
  return (
    <>
      <Switch label="Keep running in the tray" on={s.on.keepInTray} />
      <Switch label="Start with Windows" on={s.on.startWithWindows} />
      <Switch label="Send sign-ins to the right account" on={s.on.signInRouting} />
      <dl class="set">
        <dt>MCP bridge</dt>
        <dd class="mut">{later}</dd>
        <dt>Drive</dt>
        <dd>{drive(s)}</dd>
        <dt>Folder roots</dt>
        <dd>
          {s.folderRoots.length === 0 ? (
            <span class="mut">None</span>
          ) : (
            s.folderRoots.map((r) => (
              <div key={r.name}>
                <b>{r.name}</b> <span class="mono">{r.path}</span>
              </div>
            ))
          )}
        </dd>
      </dl>
    </>
  );
}

function Open() {
  const [view, setView] = useState<SettingsView | null>(null);
  const [error, setError] = useState('');
  useEffect(() => {
    let open = true;
    call('settings.read').then(
      (r) => open && setView(r),
      (e) => open && setError(e instanceof BridgeFailure ? statusText(e.code, { message: e.message }).text : String(e)),
    );
    return () => {
      open = false;
    };
  }, []);
  const close = () => (settingsOpen.value = false);
  return (
    <Dialog
      title="Settings"
      summary={`Changing settings: ${later.toLowerCase()}`}
      onClose={close}
      actions={
        <button type="button" class="btn pri" onClick={close}>
          Close
        </button>
      }
    >
      {view ? <Body s={view} /> : <p class="mut">{error || 'Reading settings…'}</p>}
    </Dialog>
  );
}

export const SettingsDialog = () => (settingsOpen.value ? <Open /> : null);
