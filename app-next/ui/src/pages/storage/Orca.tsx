// The Orca page (UI-51, its own page since UI-53): Orca's workers by project and Run, what Orca takes on disk, and Clean. A worker's size is
// that of its transcripts in the last Scan, so nothing is counted twice; the same chats carry the Orca label elsewhere.
import { signal } from '@preact/signals';
import { useEffect } from 'preact/hooks';
import { BridgeFailure, runJob, type OrcaCleanupPreview, type OrcaCleanupReport, type OrcaRow, type OrcaToggles, type OrcaView,
  type StorageApplyView } from '../../bridge';
import { Dialog } from '../../components/Dialog';
import { Icon } from '../../components/Icon';
import { ListView, Row } from '../../components/ListView';
import { clickRow, lit, noTextSelect, tickBox, useSelectionKeys, type Picks } from '../../components/selection';
import { size } from '../../shell/format';
import { statusText } from '../../shell/statusText';
import { chatId } from './filter';
import { orcaVerdict, toggleWarnings } from './orcaVerdict';
import { scan, scanning, startScan } from './store';
import './Orca.css';

const view = signal<OrcaView | undefined>(undefined);
const reading = signal(false);
const problem = signal('');
const ticked = signal<Set<string>>(new Set());
type Ask = { title: string; text: string; run: () => void } | { results: StorageApplyView };
const dialog = signal<Ask | undefined>(undefined);
const labels = signal<Set<string> | undefined>(undefined);
let askedLabels = false;
const preview = signal<OrcaCleanupPreview | undefined>(undefined);
const previewing = signal(false);

const failureText = (error: unknown) =>
  error instanceof BridgeFailure ? (error.code === 'invalid' ? error.message : statusText(error.code, { message: error.message }).text) : String(error);

async function load() {
  if (reading.value) return;
  reading.value = true;
  problem.value = '';
  try {
    view.value = await runJob('storage.orca.view', undefined).result;
    const listed = new Set(view.value.workers.map((w) => w.id));
    ticked.value = new Set([...ticked.value].filter((id) => listed.has(id)));
  } catch (error) {
    problem.value = failureText(error);
  } finally {
    reading.value = false;
  }
}

async function act(start: () => { result: Promise<StorageApplyView> }) {
  dialog.value = undefined;
  reading.value = true;
  problem.value = '';
  try {
    dialog.value = { results: await start().result };
  } catch (error) {
    problem.value = failureText(error);
  }
  reading.value = false;
  await load();
}

async function askPreview() {
  previewing.value = true;
  problem.value = '';
  try {
    preview.value = await runJob('storage.orca.cleanup.preview', undefined).result;
  } catch (error) {
    problem.value = failureText(error);
  }
  previewing.value = false;
}

const when = (ms: number) => new Date(ms).toLocaleString();

function cleanupLine(report: OrcaCleanupReport) {
  if (report.reason) return report.reason;
  const last = report.lastRunAt === null ? 'no run yet'
    : `last run ${when(report.lastRunAt)} (${report.trigger}), removed ${report.removed}, freed ${size(report.freedBytes)}`;
  return `${last}; ${report.nextRunAt === null ? 'no cleanup rule is on' : `next run ${when(report.nextRunAt)}`}`;
}

// Orca's own Workspace Cleanup, shown only: the rules are Orca's, and nothing here runs them
function Cleanup({ report, toggles, off }: { report: OrcaCleanupReport; toggles: OrcaToggles; off: boolean }) {
  const now = preview.value;
  return (
    <div class="orcaclean">
      {report.chatsDeleted > 0 && (
        <div class="msg err stx" role="alert">
          <Icon name="warn" />
          <span class="tx">
            Orca deleted {report.chatsDeleted} chat{report.chatsDeleted === 1 ? '' : 's'} permanently in its recent cleanup runs (freed{' '}
            {size(report.chatsFreedBytes)}). Keep “delete transcripts with workspace” off in Orca → Settings → Workspace Cleanup.
          </span>
        </div>
      )}
      {toggleWarnings(toggles).map((text) => (
        <div class="msg err stx" role="alert" key={text}>
          <Icon name="warn" />
          <span class="tx">{text}</span>
        </div>
      ))}
      <div>Orca auto-cleanup: {cleanupLine(report)}</div>
      <div>
        <button type="button" class="btn" disabled={off || previewing.value} onClick={() => void askPreview()}>
          {previewing.value ? 'Asking Orca…' : 'Preview'}
        </button>
        {now && <span>{now.reason || `Orca would remove ${now.count} workspace${now.count === 1 ? '' : 's'} (${size(now.bytes)})`}</span>}
      </div>
      <div class="tm">Rules live in Orca → Settings → Workspace Cleanup.</div>
    </div>
  );
}

async function loadLabels() {
  askedLabels = true;
  try {
    labels.value = new Set((await runJob('storage.orca.labels', undefined).result).ids);
  } catch {
    // only the label is missing
  }
}

const none = new Set<string>();

/** The chat ids of Orca's workers, asked when first needed and again for each new Scan. */
export function useOrcaLabels(scannedAt: string | undefined) {
  useEffect(() => void loadLabels(), [scannedAt]);
  return labels.value ?? none;
}

/** "Orca" beside a chat that one of Orca's workers ran; <paramref> is a chat id or a storage key (harness:id.tag). */
export function OrcaMark({ id }: { id: string }) {
  if (!askedLabels) void loadLabels();
  return labels.value?.has(chatId(id)) ? <span class="tm" title="Run by an Orca worker"> · Orca</span> : null;
}

const sizes = signal<{ at: string; worktrees: number; bytes: number } | undefined>(undefined);
let sizing: string | undefined;

/** What Orca's worktrees take, measured once per Scan; undefined until then. */
export function useOrcaSize(scannedAt: string | undefined) {
  useEffect(() => {
    if (scannedAt === undefined || sizing === scannedAt) return;
    sizing = scannedAt;
    void (async () => {
      try {
        const found = await runJob('storage.orca.size', undefined).result;
        sizes.value = { at: scannedAt, ...found };
      } catch {
        // the row stays without a size, and the next visit asks again
        sizing = undefined;
      }
    })();
  }, [scannedAt]);
  return sizes.value?.at === scannedAt ? sizes.value : undefined;
}

const picks = (): Picks => ({ list: 'orca', set: ticked.value, save: (next) => (ticked.value = next) });

// a resting worker with a transcript, or with none known: that one is only released
const cleanable = (w: OrcaRow) => w.state !== 'live' && (w.keys.length > 0 || !w.harness);

function Worker({ row }: { row: OrcaRow }) {
  const open = cleanable(row);
  return (
    <Row
      class={`${open ? '' : 'mu'}${lit('orca', row.id) ? ' hl' : ''}`}
      data-sel={open ? row.id : undefined}
      onClick={open ? (e) => clickRow(e, row.id, 'orca') : undefined}
      onMouseDown={noTextSelect}
      cells={[
        <input type="checkbox" class="cx" checked={ticked.value.has(row.id)} disabled={!open} aria-label={`Tick ${row.name}`}
          onChange={(e) => tickBox(e, row.id, picks())} />,
        <span title={row.name}>{row.name}</span>,
        row.role,
        row.state,
        row.harness || <span title="Orca, transcript unknown: Clean only releases it">Orca, transcript unknown</span>,
        <span class="tm num">{row.bytes === null ? '–' : size(row.bytes)}</span>,
        <span title={row.workspace}>{row.workspace.split('\\').pop()}</span>,
        <span title={row.runId}>{row.runId}</span>,
      ]}
    />
  );
}

// by project, then Run, in the order the host listed them (newest first)
function grouped(rows: OrcaRow[]) {
  const groups = new Map<string, OrcaRow[]>();
  for (const row of rows) {
    const key = `${row.project || 'no project'} · ${row.runId}`;
    groups.set(key, [...(groups.get(key) ?? []), row]);
  }
  return [...groups].sort(([a], [b]) => a.split(' · ')[0].localeCompare(b.split(' · ')[0]));
}

function confirmClean() {
  const ids = [...ticked.value];
  dialog.value = {
    title: 'Clean Orca workers',
    text: `Release ${ids.length} worker${ids.length === 1 ? '' : 's'} in Orca, then delete their transcripts with Delete’s own checks? A recently used or running one is left alone, and one whose transcript is unknown is only released.`,
    run: () => void act(() => runJob('storage.orca.clean', { ids })),
  };
}

const confirmRemove = (id: string, path: string) =>
  (dialog.value = {
    title: 'Remove worktree',
    text: `Remove ${path} through Orca? It is checked again first and never forced.`,
    run: () => void act(() => runJob('storage.orca.worktree.remove', { worktreeId: id })),
  });

function Ask() {
  const now = dialog.value;
  if (!now) return null;
  const close = () => (dialog.value = undefined);
  const results = 'results' in now ? now.results : undefined;
  return (
    <Dialog key={results ? 'orca-results' : 'orca-ask'} title={'title' in now ? now.title : 'Result'} wide={!!results} onClose={close}
      actions={
        <>
          <button type="button" class="btn" autofocus onClick={close}>
            {results ? 'Close' : 'Cancel'}
          </button>
          {'run' in now && (
            <button type="button" class="btn dng" onClick={now.run}>
              {now.title.startsWith('Remove') ? 'Remove' : 'Clean'}
            </button>
          )}
        </>
      }
    >
      {'text' in now ? <p class="sttext">{now.text}</p> : (
        <ListView label="Results" cols="minmax(0,260px) 80px minmax(0,1fr)" head={['Worker', 'Result', 'Why']}>
          {now.results.results.map((r) => <Row key={r.key} cells={[r.title, r.status, <span title={r.reason}>{r.reason}</span>]} />)}
        </ListView>
      )}
    </Dialog>
  );
}

/** The Orca page. A new Scan gives the workers new sizes. */
export function OrcaGroup() {
  const scannedAt = scan.value?.scannedAt;
  useEffect(() => void load(), [scannedAt]);
  useSelectionKeys(picks(), scannedAt ?? '');
  const now = view.value;
  const off = now?.off ?? '';
  return (
    <>
      <div class="ph">
        <div class="tl">
          <h1>Orca</h1>
          <div class="meta">{reading.value ? 'Reading Orca…' : !scan.value ? 'Press Scan to see sizes and to clean.' : `${now?.workers.length ?? 0} workers`}</div>
        </div>
        <button type="button" class="btn" disabled={scanning.value} onClick={() => void startScan()}>
          <Icon name="refresh" />
          Scan
        </button>
      </div>
      {problem.value && <div class="msg err stx" role="alert"><Icon name="warn" /><span class="tx">{problem.value}</span></div>}
      {now?.problem && <div class="msg err stx" role="alert"><Icon name="warn" /><span class="tx">Orca data could not be read ({now.problem}).</span></div>}
      {off && <div class="msg inf stx" role="status"><Icon name="info" /><span class="tx">{off}</span></div>}
      <div class="tool">
        <button type="button" class="btn dng" disabled={!ticked.value.size || !!off || reading.value} title={off || undefined} onClick={confirmClean}>
          <Icon name="trash" />
          Clean ticked…
        </button>
      </div>
      <ListView id="orca" label="Orca workers" cols="30px minmax(160px,1fr) 80px 70px 150px 80px minmax(0,160px) minmax(0,150px)"
        head={['', 'Name', 'Role', 'State', 'Harness', <span class="num">Size</span>, 'Workspace', 'Run']}>
        {grouped(now?.workers ?? []).map(([title, rows]) => (
          <>
            <div class="lg" key={title}>{title} <span class="ct">{rows.length}</span></div>
            {rows.map((row) => <Worker key={row.id} row={row} />)}
          </>
        ))}
        {now && !now.workers.length && <div class="emp">No Orca workers.</div>}
      </ListView>
      <div class="orcaside">
      {!!now?.worktrees.length && (
        <ListView label="Orca worktrees" cols="minmax(0,1fr) minmax(0,1fr) minmax(0,180px) 90px" head={['Worktree', 'Kept because', 'Orca’s cleanup', '']}>
          {now.worktrees.map((t) => {
            const verdict = `Orca: ${orcaVerdict(t.path, preview.value?.rows, now.cleanup.rows)}`;
            return (
              <Row key={t.id} cells={[
                <span title={t.path}>{t.path}</span>,
                <span title={t.blocked}>{t.blocked}</span>,
                <span title={verdict}>{verdict}</span>,
                <button type="button" class="btn" disabled={!!t.blocked || !!off || reading.value} onClick={() => confirmRemove(t.id, t.path)}>Remove…</button>,
              ]} />
            );
          })}
        </ListView>
      )}
      {now && <Cleanup report={now.cleanup} toggles={now.toggles} off={!!off} />}
      <ListView label="Orca data"cols="minmax(0,1fr) 90px" head={['Orca data (sizes only)', <span class="num">Size</span>]}>
        {(now?.data ?? []).map((d) => <Row key={d.name} cells={[d.name, <span class="tm num">{size(d.bytes)}</span>]} />)}
      </ListView>
      </div>
      <Ask />
    </>
  );
}
