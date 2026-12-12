// The Quarantine view (UI-48): chats whose paths were too long for the Recycle Bin, until they are purged.
import { signal } from '@preact/signals';
import { useEffect, useState } from 'preact/hooks';
import { BridgeFailure, call, runJob, type QuarantineRow, type QuarantineView } from '../../bridge';
import { Dialog } from '../../components/Dialog';
import { Icon } from '../../components/Icon';
import { ListView, Row } from '../../components/ListView';
import { size } from '../../shell/format';
import { statusText } from '../../shell/statusText';

const held = signal<QuarantineView | undefined>(undefined);
const picked = signal('');
const message = signal('');
const failed = signal(false);
const busy = signal(false);

const day = (iso: string) => (iso ? new Date(iso).toLocaleDateString('sv-SE') : 'unknown');

const elsewhere = 'purged, or being purged by another app';

const said = (text: string, error = false) => {
  message.value = text;
  failed.value = error;
};

const failureText = (error: unknown) =>
  error instanceof BridgeFailure ? (error.code === 'invalid' ? error.message : statusText(error.code, { message: error.message }).text) : String(error);

async function load() {
  try {
    held.value = await call('storage.quarantine.list');
  } catch (error) {
    said(failureText(error), true);
  }
}

// one write at a time; the list is read again also after a failure, as a part of it may be done
async function run(work: () => Promise<{ message: string }>) {
  if (busy.value) return;
  busy.value = true;
  said('');
  try {
    said((await work()).message);
  } catch (error) {
    said(failureText(error), true);
  }
  await load();
  busy.value = false;
}

const restore = (row: QuarantineRow) => run(() => call('storage.quarantine.restore', { id: row.id }));

const purge = (confirm: string) => run(() => runJob('storage.quarantine.purge', { confirm }).result);

function PurgeDialog({ count, onClose }: { count: number; onClose: () => void }) {
  const [typed, setTyped] = useState('');
  return (
    <Dialog
      title="Purge now"
      onClose={onClose}
      actions={
        <>
          <button type="button" class="btn" autofocus onClick={onClose}>
            Cancel
          </button>
          <button type="button" class="btn dng" disabled={typed !== 'PURGE'} onClick={() => {
            onClose();
            void purge(typed);
          }}>
            Purge now
          </button>
        </>
      }
    >
      <p class="sttext">
        {`Delete ${count} quarantined chat${count === 1 ? '' : 's'} for good? Nothing goes to the Recycle Bin, and it cannot be undone.\n\nType PURGE to confirm.`}
      </p>
      <input class="stpath" type="text" aria-label="Type PURGE to confirm" value={typed} onInput={(e) => setTyped(e.currentTarget.value)} />
    </Dialog>
  );
}

export function Quarantine() {
  const [asking, setAsking] = useState(false);
  useEffect(() => {
    said('');
    void load();
  }, []);
  const rows = held.value?.rows ?? [];
  const chosen = rows.find((r) => r.id === picked.value);
  // what another app has taken is listed, but is not in the quarantine any more
  const here = rows.filter((r) => !r.elsewhere);
  return (
    <>
      <div class="tool">
        <span class="meta">
          {held.value ? `${here.length} item${here.length === 1 ? '' : 's'}, ${size(held.value.bytes)} in quarantine` : 'Reading the quarantine…'}
        </span>
        <button type="button" class="btn" disabled={!chosen || chosen.partial || chosen.elsewhere || busy.value} onClick={() => chosen && void restore(chosen)}>
          <Icon name="pull" />
          Restore
        </button>
        <button type="button" class="btn dng" disabled={!here.length || busy.value} onClick={() => setAsking(true)}>
          <Icon name="trash" />
          Purge now…
        </button>
      </div>
      {message.value && (
        <div class={`msg ${failed.value ? 'err' : 'inf'} stx`} role={failed.value ? 'alert' : 'status'}>
          <Icon name={failed.value ? 'warn' : 'info'} />
          <span class="tx">{message.value}</span>
        </div>
      )}
      <ListView id="storage-quarantine" label="Quarantined chats" cols="minmax(0,1fr) 90px minmax(100px,max-content) minmax(0,1fr)" head={['Title', <span class="num">Size</span>, 'Purged on', 'Was in']}>
        {rows.map((r) => (
          <Row
            key={r.id}
            class={picked.value === r.id ? 'hl' : undefined}
            tabIndex={0}
            onClick={() => (picked.value = r.id)}
            onKeyDown={(e) => {
              if (e.key === 'Enter' || e.key === ' ') picked.value = r.id;
            }}
            cells={[
              <span title={r.title}>{r.title}</span>,
              <span class="tm num">{size(r.bytes)}</span>,
              <span class="tm" title={r.elsewhere ? elsewhere : undefined}>{r.elsewhere ? elsewhere : r.partial ? 'partly deleted' : day(r.purgeAfter)}</span>,
              <span title={r.folder}>{r.folder}</span>,
            ]}
          />
        ))}
        {held.value && !rows.length && <div class="emp">Nothing is in quarantine.</div>}
      </ListView>
      {asking && <PurgeDialog count={here.length} onClose={() => setAsking(false)} />}
    </>
  );
}
