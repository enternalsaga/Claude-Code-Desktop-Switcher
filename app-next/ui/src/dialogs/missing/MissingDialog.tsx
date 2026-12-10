// "Why is a chat missing?" (sc06 step 1): the transcripts the profile does not list, and what a repair would do. Reads only.
import { useEffect, useState } from 'preact/hooks';
import { BridgeFailure, runJob, type MissingChat } from '../../bridge';
import { Dialog } from '../../components/Dialog';
import { Icon } from '../../components/Icon';
import { ListView, Row } from '../../components/ListView';
import { statusText } from '../../shell/statusText';
import { missingFor } from './store';
import './missing.css';

const reasons: Record<string, string> = { 'no-record': 'No chat record', archived: 'Archived', 'listed-in-other-profile': 'Listed in another profile' };

// the 16 px icons of the mockup that the shell's set does not have
const Glyph = ({ d }: { d: string }) => (
  <svg class="ic" viewBox="0 0 16 16" aria-hidden="true">
    <path d={d} />
  </svg>
);
const eye = 'M1.5 8S4 3.5 8 3.5 14.5 8 14.5 8 12 12.5 8 12.5 1.5 8 1.5 8zM6 8a2 2 0 1 0 4 0a2 2 0 1 0-4 0';
const wrench = 'M10.5 2a3.5 3.5 0 0 0-3.3 4.6L2.6 11.2a1.4 1.4 0 0 0 2 2l4.6-4.6A3.5 3.5 0 0 0 14 5.5l-2 .6-1.6-1.6.6-2A3.4 3.4 0 0 0 10.5 2z';
const copy = 'M5.5 5.5h8v8h-8zM3 10.5V2.5h8';

const when = (iso: string) => new Date(iso).toLocaleString('sv-SE', { dateStyle: 'short', timeStyle: 'short' });
const reason = (c: MissingChat) => reasons[c.reason] ?? c.reason;
const title = (c: MissingChat) => c.title || '(no title)';

type Scan = { chats?: MissingChat[]; error?: string; done: number; total: number; text: string };

function useScan(profileId: string) {
  const [attempt, setAttempt] = useState(0);
  const [scan, setScan] = useState<Scan>({ done: 0, total: 0, text: '' });
  useEffect(() => {
    let open = true;
    setScan({ done: 0, total: 0, text: 'Reading chat records…' });
    const job = runJob('missing.find', { profileId }, (p) => open && setScan({ done: p.done, total: p.total, text: p.text }));
    job.result.then(
      (r) => open && setScan({ chats: r.chats, done: 0, total: 0, text: '' }),
      (e) => {
        const text = e instanceof BridgeFailure ? statusText(e.code, { message: e.message }).text : String(e);
        if (open) setScan({ error: text, done: 0, total: 0, text: '' });
      },
    );
    return () => {
      open = false;
      job.cancel();
    };
  }, [profileId, attempt]);
  return { ...scan, retry: () => setAttempt(attempt + 1) };
}

function Steps({ at }: { at: number }) {
  return (
    <div class="steps">
      {['Found', 'Preview', 'Repair'].map((label, i) => (
        <>
          {i > 0 && <span class="stl" aria-hidden="true" />}
          <span class={`step${i === at ? ' on' : ''}${i < at ? ' dn' : ''}`}>
            <b>{i < at ? '✓' : i + 1}</b>
            {label}
          </span>
        </>
      ))}
    </div>
  );
}

function Open({ profileId, name }: { profileId: string; name: string }) {
  const { chats, error, done, total, text, retry } = useScan(profileId);
  const [preview, setPreview] = useState(false);
  const close = () => (missingFor.value = null);
  const fixable = chats?.filter((c) => c.fixable).length ?? 0;
  const copyList = () => void navigator.clipboard.writeText((chats ?? []).map((c) => [title(c), when(c.lastActivity), reason(c), c.path].join('\t')).join('\r\n'));

  const cols = `30px minmax(0,1fr) 128px 150px${preview ? ' 160px' : ''}`;
  return (
    <Dialog
      title={`Why is a chat missing? · Claude · ${name}`}
      onClose={close}
      summary={chats && `${chats.length} found · ${fixable} can be repaired`}
      actions={
        <>
          <button type="button" class="ib bd" aria-label="Copy list" title="Copy list" disabled={!chats?.length} onClick={copyList}>
            <Glyph d={copy} />
          </button>
          <button type="button" class="ib bd" aria-label="Close" title="Close" onClick={close}>
            <Icon name="x" />
          </button>
          <button type="button" class={`btn${preview ? '' : ' pri'}`} disabled={!chats?.length} onClick={() => setPreview(true)}>
            <Glyph d={eye} />
            Preview
          </button>
          <button type="button" class="btn" disabled title="Available in a later version">
            <Glyph d={wrench} />
            Repair
          </button>
        </>
      }
    >
      <Steps at={preview ? 1 : 0} />
      {error && (
        <div class="msg err" role="alert">
          <Icon name="warn" />
          <span class="tx">{error}</span>
          <button type="button" class="btn" onClick={retry}>
            <Icon name="refresh" />
            Retry
          </button>
        </div>
      )}
      <ListView label="Transcripts without a chat record" cols={cols} head={['', 'Title', 'Last activity', 'Reason', ...(preview ? ['Will do'] : [])]}>
        {chats?.map((c) => (
          <Row
            key={c.path}
            class={c.fixable ? undefined : 'mu'}
            title={c.path}
            cells={[
              <input type="checkbox" class="cx" checked={c.fixable} disabled aria-label={`Repair ${title(c)}`} />,
              title(c),
              <span class="tm">{when(c.lastActivity)}</span>,
              reason(c),
              ...(preview ? [<span class="ds skip">{c.fixable ? <Glyph d={wrench} /> : <Glyph d="M4 8h8" />}{c.fixable ? 'Create chat record' : '—'}</span>] : []),
            ]}
          />
        ))}
        {chats && !chats.length && <div class="emp">Every transcript is listed.</div>}
        {!chats && !error && (
          <div class="emp prog" role="status">
            {text}
            {total > 0 && (
              <>
                <span class="pbar">
                  <i style={{ width: `${(100 * done) / total}%` }} />
                </span>
                {done} of {total}
              </>
            )}
          </div>
        )}
      </ListView>
    </Dialog>
  );
}

export function MissingDialog() {
  const p = missingFor.value;
  return p && <Open key={p.id} profileId={p.id} name={p.name} />;
}
