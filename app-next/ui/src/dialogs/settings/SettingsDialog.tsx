// The Settings dialog: what the app and the old switcher have set. Each change is written at once.
import { useEffect, useState } from 'preact/hooks';
import { call, type SettingsView } from '../../bridge';
import { Dialog } from '../../components/Dialog';
import { McpBridge } from '../../pages/chats/harness/McpBridge';
import { Refusal } from '../profile/ProfileDialogs';
import { PickHint, RoutingQuestion } from '../profile/routing';
import { applyTheme } from '../../shell/theme';
import { failureText } from '../profile/store';
import { CutoverAction, CutoverDialog } from './Cutover';
import { settingsOpen } from './store';
import './settings.css';

const drive = (s: SettingsView) => (s.driveKind === 'custom' ? s.drive : s.driveKind === 'google' ? `Google Drive folder “${s.drive}”` : 'Not set up');

const Switch = ({ label, on, change }: { label: string; on: boolean; change: (on: boolean) => void }) => (
  <label class="opt">
    <input
      type="checkbox"
      checked={on}
      onChange={(e) => {
        const to = e.currentTarget.checked;
        e.currentTarget.checked = on; // the tick follows what was written, not the click
        change(to);
      }}
    />
    <span>{label}</span>
  </label>
);

interface Changes {
  tray: (on: boolean) => void;
  startup: (on: boolean) => void;
  signIns: (on: boolean) => void;
  theme: (choice: string) => void;
  move: () => void;
}

function Body({ s, change }: { s: SettingsView; change: Changes }) {
  return (
    <>
      <Switch label="Keep running in the tray" on={s.on.keepInTray} change={change.tray} />
      <Switch label="Start with Windows" on={s.on.startWithWindows} change={change.startup} />
      <Switch label="Send sign-ins to the right account" on={s.on.signInRouting} change={change.signIns} />
      <dl class="set">
        <dt>Theme</dt>
        <dd>
          <select class="cmb" aria-label="Theme" value={s.theme} onChange={(e) => {
            const to = e.currentTarget.value;
            e.currentTarget.value = s.theme; // it shows what was written, not the click
            change.theme(to);
          }}>
            <option value="system">System</option>
            <option value="light">Light</option>
            <option value="dark">Dark</option>
          </select>
        </dd>
        <dt>MCP bridge</dt>
        <dd>
          <McpBridge />
        </dd>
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
      <CutoverAction open={change.move} />
    </>
  );
}

function Open() {
  const [view, setView] = useState<SettingsView | null>(null);
  const [failed, setFailed] = useState<{ text: string; retry: () => void } | null>(null);
  const [note, setNote] = useState('');
  const [routing, setRouting] = useState<'ask' | 'pick' | null>(null);
  const [moving, setMoving] = useState(false);

  const attempt = async (write: () => Promise<void>) => {
    setFailed(null);
    setNote('');
    try {
      await write();
    } catch (e) {
      setFailed({ text: failureText(e), retry: () => void attempt(write) });
    }
  };
  const show = (next: SettingsView) => {
    applyTheme(next.theme);
    setView(next);
  };
  const read = async () => show(await call('settings.read'));
  useEffect(() => void attempt(read), []);

  const set = (change: { keepInTray?: boolean; startWithWindows?: boolean; theme?: string }) =>
    void attempt(async () => show(await call('settings.set', { keepInTray: null, startWithWindows: null, listSort: null, theme: null, ...change })));
  const route = (on: boolean) =>
    void attempt(async () => {
      const r = await call('routing.set', { on });
      await read();
      if (r.pickNeeded) setRouting('pick');
      else if (on) setNote('Sign-in routing is on. Browser sign-ins now go to the account that asked for them.');
      else setNote(['Sign-in routing is off. Browser sign-ins go to your original account again.', ...r.done].join(' · '));
    });

  const close = () => (settingsOpen.value = false);
  if (routing === 'ask')
    return (
      <RoutingQuestion
        onAnswer={(yes) => {
          setRouting(null);
          if (yes) route(true);
        }}
        onClose={() => setRouting(null)}
      />
    );
  if (routing === 'pick') return <PickHint onClose={() => setRouting(null)} />;
  if (moving) return <CutoverDialog onClose={() => setMoving(false)} />;
  return (
    <Dialog
      title="Settings"
      summary="Changes are saved at once"
      onClose={close}
      actions={
        <button type="button" class="btn pri" onClick={close}>
          Close
        </button>
      }
    >
      {failed && <Refusal text={failed.text} retry={failed.retry} />}
      {note && <p role="status">{note}</p>}
      {view ? (
        <Body s={view} change={{ tray: (on) => set({ keepInTray: on }), startup: (on) => set({ startWithWindows: on }), signIns: (on) => (on ? setRouting('ask') : route(false)), move: () => setMoving(true), theme: (theme) => set({ theme }) }} />
      ) : (
        !failed && <p class="mut">Reading settings…</p>
      )}
    </Dialog>
  );
}

export const SettingsDialog = () => (settingsOpen.value ? <Open /> : null);
