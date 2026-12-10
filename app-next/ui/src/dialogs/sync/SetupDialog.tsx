// "Drive settings": set up or join a sync folder, and the folder roots of this computer. The passphrase is sent to the host
// once and kept nowhere here.
import { useEffect, useState } from 'preact/hooks';
import { call, runJob, type SyncStatusView } from '../../bridge';
import { Dialog } from '../../components/Dialog';
import { Icon } from '../../components/Icon';
import { failureText, loadStatus, refreshDrive, status } from '../../pages/drive/store';
import { setupOpen } from './store';
import './sync.css';

/** "a<index>" a Drive account, "folder" a folder typed by hand. */
type Where = string;

const place = (where: Where, path: string) => ({
  accountIndex: where === 'folder' ? null : Number(where.slice(1)),
  customPath: where === 'folder' ? path.trim() : null,
});

function Roots({ now, onError }: { now: SyncStatusView; onError: (text: string) => void }) {
  const [name, setName] = useState('');
  const [path, setPath] = useState('');
  const change = async (work: Promise<SyncStatusView>) => {
    try {
      status.value = await work;
      setName('');
      setPath('');
      onError('');
    } catch (e) {
      onError(failureText(e));
    }
  };
  return (
    <fieldset class="fld">
      <legend>Folder roots (where project folders live on this computer)</legend>
      {now.roots.map((r) => (
        <div class="rootline">
          <b>{r.name}</b>
          <span class="tm">{r.path}</span>
          <button type="button" class="ib" aria-label={`Remove ${r.name}`} title={`Remove ${r.name}`} onClick={() => void change(call('sync.roots.remove', { name: r.name }))}>
            <Icon name="trash" />
          </button>
        </div>
      ))}
      <div class="rootline">
        <input type="text" aria-label="Root name" placeholder="Name" value={name} onInput={(e) => setName(e.currentTarget.value)} />
        <input type="text" aria-label="Root path" placeholder="D:\Projects" value={path} onInput={(e) => setPath(e.currentTarget.value)} />
        <button type="button" class="ib bd" aria-label="Add folder root" title="Add folder root" disabled={!name || !path} onClick={() => void change(call('sync.roots.set', { name, path }))}>
          <Icon name="plus" />
        </button>
      </div>
    </fieldset>
  );
}

function Open() {
  const now = status.value;
  const [where, setWhere] = useState<Where>('folder');
  const [path, setPath] = useState('');
  const [existing, setExisting] = useState(false);
  const [pass, setPass] = useState('');
  const [again, setAgain] = useState('');
  const [ack, setAck] = useState(false);
  const [busy, setBusy] = useState(false);
  const [problems, setProblems] = useState<string[]>([]);
  const close = () => (setupOpen.value = false);
  const fail = (e: unknown) => setProblems([failureText(e)]);

  useEffect(() => void loadStatus(), []);
  useEffect(() => {
    const first = now?.accounts.find((a) => a.mounted);
    if (first) setWhere(`a${first.index}`);
  }, [now?.accounts.length]);
  // a folder that already has a sync file only needs its passphrase
  const look = async (w: Where, p: string) => {
    try {
      setExisting((await call('sync.setup.check', place(w, p))).existing);
    } catch (e) {
      fail(e);
    }
  };
  useEffect(() => {
    if (where !== 'folder') void look(where, '');
  }, [where]);

  async function setUp() {
    setBusy(true);
    setProblems([]);
    try {
      const result = await runJob('sync.setup', { ...place(where, path), passphrase: pass, confirmation: again, acknowledged: ack }).result;
      if (result.problems.length) return setProblems(result.problems);
      setPass('');
      setAgain('');
      await refreshDrive();
      close();
    } catch (e) {
      fail(e);
    } finally {
      setBusy(false);
    }
  }

  return (
    <Dialog
      title="Drive settings"
      onClose={() => !busy && close()}
      summary={busy ? 'Setting up…' : now?.state === 'ready' ? 'Set up on this machine' : ''}
      actions={
        <>
          <button type="button" class="ib bd" aria-label="Close" title="Close" disabled={busy} onClick={close}>
            <Icon name="x" />
          </button>
          <button type="button" class="btn pri" disabled={busy || !pass || (where === 'folder' && !path.trim())} onClick={() => void setUp()}>
            <Icon name="check" />
            {existing ? 'Join' : 'Set up'}
          </button>
        </>
      }
    >
      {problems.map((p) => (
        <div class="msg err" role="alert">
          <Icon name="warn" />
          <span class="tx">{p}</span>
        </div>
      ))}
      <fieldset class="fld">
        <legend>Sync folder</legend>
        {now?.accounts.map((a) => (
          <label class="opt">
            <input type="radio" name="where" checked={where === `a${a.index}`} disabled={!a.mounted} onChange={() => setWhere(`a${a.index}`)} />
            Google Drive: {a.label}
            {!a.mounted && ' (not mounted)'}
          </label>
        ))}
        <label class="opt">
          <input type="radio" name="where" checked={where === 'folder'} onChange={() => setWhere('folder')} />
          Another folder
        </label>
        {where === 'folder' && <input type="text" aria-label="Sync folder path" placeholder="G:\My Drive\HarnessSync" value={path} onInput={(e) => setPath(e.currentTarget.value)} onBlur={() => path.trim() && void look('folder', path)} />}
      </fieldset>
      <div class="fld">
        <label for="sync-pass">Passphrase{existing ? ' of this folder' : ' (12 characters or more)'}</label>
        <input id="sync-pass" type="password" autocomplete="off" value={pass} onInput={(e) => setPass(e.currentTarget.value)} />
        {!existing && (
          <>
            <label for="sync-again">Type it again</label>
            <input id="sync-again" type="password" autocomplete="off" value={again} onInput={(e) => setAgain(e.currentTarget.value)} />
            <label class="opt">
              <input type="checkbox" class="cx" checked={ack} onChange={() => setAck(!ack)} />I understand that a lost passphrase cannot be recovered.
            </label>
          </>
        )}
      </div>
      {now && <Roots now={now} onError={(text) => setProblems(text ? [text] : [])} />}
    </Dialog>
  );
}

export function SetupDialog() {
  return setupOpen.value ? <Open /> : null;
}
