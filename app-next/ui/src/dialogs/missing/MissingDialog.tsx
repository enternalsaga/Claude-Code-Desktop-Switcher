// "Why is a chat missing?" (sc06): the transcripts the profile does not list, what a repair would do, and the repair.
import { useEffect, useState } from 'preact/hooks';
import { BridgeFailure, runJob, type MissingChat, type RepairResult } from '../../bridge';
import { Dialog } from '../../components/Dialog';
import { Icon } from '../../components/Icon';
import { ListView, Row } from '../../components/ListView';
import { chatsId, refreshChats } from '../../pages/chats/store';
import { statusText } from '../../shell/statusText';
import type { ShellProfile } from '../../shell/store';
import { Refusal } from '../profile/ProfileDialogs';
import { missingFor } from './store';
import './missing.css';
import { isTicked } from './picks';

const reasons: Record<string, string> = {
  'no-record': 'No chat record',
  archived: 'Archived',
  'listed-in-other-profile': 'Listed in another profile',
  'no-thread-row': 'Not in Codex’s list',
  'not-in-session-index': 'Codex lists it; only the old index has no line',
  'compressed-rollout': 'Compressed rollout',
  'provider-mismatch': 'Other model provider',
};

// what the two harnesses word differently
const words = {
  claude: { name: 'Claude', find: 'missing.find', repair: 'missing.repair', fix: 'Create chat record', none: 'Every transcript is listed.' },
  codex: { name: 'Codex', find: 'codexMissing.find', repair: 'codexMissing.repair', fix: 'Add to Codex’s list', none: 'Every rollout is listed.' },
} as const;
type Words = (typeof words)[keyof typeof words];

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

const failure = (e: unknown) => (e instanceof BridgeFailure ? statusText(e.code, { message: e.message }).text : String(e));

type Scan = { chats?: MissingChat[]; error?: string; done: number; total: number; text: string };

function useScan(profileId: string, { find }: Words) {
  const [attempt, setAttempt] = useState(0);
  const [scan, setScan] = useState<Scan>({ done: 0, total: 0, text: '' });
  useEffect(() => {
    let open = true;
    setScan({ done: 0, total: 0, text: 'Reading chat records…' });
    const job = runJob(find, { profileId },(p) => open && setScan({ done: p.done, total: p.total, text: p.text }));
    job.result.then(
      (r) => open && setScan({ chats: r.chats, done: 0, total: 0, text: '' }),
      (e) => open && setScan({ error: failure(e), done: 0, total: 0, text: '' }),
    );
    return () => {
      open = false;
      job.cancel();
    };
  }, [profileId, attempt]);
  return { ...scan, retry: () => setAttempt(attempt + 1) };
}

function WillDo({ fixable, fix, status }: { fixable: boolean; fix: string; status?: string }) {
  if (status === 'done')
    return (
      <span class="ds ok">
        <Icon name="check" />
        Repaired
      </span>
    );
  return (
    <span class="ds skip">
      <Glyph d={fixable ? wrench : 'M4 8h8'} />
      {fixable ? fix : '—'}
    </span>
  );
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

/** One repair of the ticked transcripts; the host reads and checks them again before writing. */
function useRepair(profileId: string, name: string, listId: string, { repair }: Words) {
  const [busy, setBusy] = useState(false);
  const [result, setResult] = useState<RepairResult>();
  const [refused, setRefused] = useState('');
  const run = async (paths: string[]) => {
    setBusy(true);
    setRefused('');
    try {
      const r = await runJob(repair, { profileId, paths }).result;
      if (r.refused === 'profile-running') setRefused(`Close ${name} first. It is running.`);
      else if (r.refused) setRefused(`${name} has no chat folder yet. Open a chat there once, then retry.`);
      else {
        setResult(r);
        void refreshChats(listId, true);
      }
    } catch (e) {
      setRefused(failure(e));
    } finally {
      setBusy(false);
    }
  };
  return { busy, result, refused, run };
}

function Open({ profile }: { profile: ShellProfile }) {
  const { id: profileId, name } = profile;
  const w = words[profile.harness === 'codex' ? 'codex' : 'claude'];
  const { chats, error, done, total, text, retry } = useScan(profileId, w);
  const [preview, setPreview] = useState(false);
  const close = () => (missingFor.value = null);
  const { busy, result, refused, run } = useRepair(profileId, name, chatsId(profile), w);
  const [flipped, setFlipped] = useState<ReadonlySet<string>>(new Set());
  const fixable = chats?.filter((c) => c.fixable).length ?? 0;
  const picked = chats?.filter((c) => isTicked(c, flipped)).map((c) => c.path) ?? [];
  const toggle = (path: string) => setFlipped(new Set(flipped.has(path) ? [...flipped].filter((p) => p !== path) : [...flipped, path]));
  const row = (path: string) => result?.rows.find((r) => r.path === path);
  const repaired = result?.rows.filter((r) => r.status === 'done').length ?? 0;
  const failed = result?.rows.find((r) => r.status === 'failed');
  const copyList = () => void navigator.clipboard.writeText((chats ?? []).map((c) => [title(c), when(c.lastActivity), reason(c), c.path].join('\t')).join('\r\n'));

  const cols = `30px minmax(0,1fr) 128px 150px${preview ? ' 160px' : ''}`;
  return (
    <Dialog
      title={`Why is a chat missing? · ${w.name} · ${name}`}
      onClose={close}
      summary={chats && (result ? `${repaired} repaired · ${chats.length - repaired} left` : `${chats.length} found · ${fixable} can be repaired`)}
      actions={
        <>
          <button type="button" class="ib bd" aria-label="Copy list" title="Copy list" disabled={!chats?.length} onClick={copyList}>
            <Glyph d={copy} />
          </button>
          <button type="button" class="ib bd" aria-label="Close" title="Close" onClick={close}>
            <Icon name="x" />
          </button>
          {!result && (
            <>
              <button type="button" class={`btn${preview ? '' : ' pri'}`} disabled={!chats?.length} onClick={() => setPreview(true)}>
                <Glyph d={eye} />
                Preview
              </button>
              <button type="button" class={`btn${preview ? ' pri' : ''}`} disabled={!preview || busy || !picked.length} onClick={() => void run(picked)}>
                <Glyph d={wrench} />
                Repair
              </button>
            </>
          )}
        </>
      }
    >
      <Steps at={result ? 3 : preview ? 1 : 0} />
      {refused && <Refusal text={refused} retry={() => void run(picked)} />}
      {result && !failed && (
        <div class="msg ok" role="status">
          <Icon name="check" />
          <span class="tx">
            {repaired} chats repaired. They are back in the list of {name}.
          </span>
        </div>
      )}
      {failed && (
        <div class="msg err" role="alert">
          <Icon name="warn" />
          <span class="tx">Nothing was repaired: {failed.reason}</span>
        </div>
      )}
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
              <input type="checkbox" class="cx" checked={isTicked(c, flipped)} disabled={!c.fixable || busy || !!result} onChange={() => toggle(c.path)} aria-label={`Repair ${title(c)}`} />,
              title(c),
              <span class="tm">{when(c.lastActivity)}</span>,
              reason(c),
              ...(preview ? [<WillDo fixable={isTicked(c, flipped)} fix={w.fix} status={row(c.path)?.status} />] : []),
            ]}
          />
        ))}
        {chats && !chats.length && <div class="emp">{w.none}</div>}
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
  return p && <Open key={p.key} profile={p} />;
}
