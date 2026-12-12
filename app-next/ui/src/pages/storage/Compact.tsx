// Compact and Uncompact (UI-50B): NTFS compression of idle chats' files, undoable. A preview that writes nothing, then the
// run; and the marker of the compacted rows of the Storage page.
import { signal } from '@preact/signals';
import { BridgeFailure, runJob, type CompactPlanView, type CompactRunView, type StorageChatPick } from '../../bridge';
import { Dialog } from '../../components/Dialog';
import { Icon } from '../../components/Icon';
import { ListView, Row } from '../../components/ListView';
import { size } from '../../shell/format';
import { statusText } from '../../shell/statusText';
import { problem, scan } from './store';

type Phase =
  | { kind: 'busy'; text: string; stop: () => void }
  | { kind: 'preview'; compress: boolean; plan: CompactPlanView; run: () => void }
  | { kind: 'results'; compress: boolean; view: CompactRunView };

const phase = signal<Phase | undefined>(undefined);
const compacted = signal<Set<string>>(new Set());

const verb = (compress: boolean) => (compress ? 'Compact' : 'Uncompact');

const failureText = (error: unknown) =>
  error instanceof BridgeFailure ? (error.code === 'invalid' ? error.message : statusText(error.code, { message: error.message }).text) : String(error);

export async function loadCompacted() {
  const keys = scan.value?.sessions.map((r) => r.key) ?? [];
  if (!keys.length) return void (compacted.value = new Set());
  try {
    compacted.value = new Set((await runJob('storage.compact.state', { keys }).result).compacted);
  } catch {
    // only the marker is missing
  }
}

export const CompactMark = ({ id }: { id: string }) =>
  compacted.value.has(id) ? <span title="Compacted: takes less space on disk than its size" aria-label="Compacted"> ⇲</span> : null;

async function job<T>(text: string, start: () => { result: Promise<T>; cancel: () => void }, report: (text: string) => void) {
  let stopped = false;
  const running = start();
  phase.value = {
    kind: 'busy', text, stop: () => {
      stopped = true;
      running.cancel();
    },
  };
  try {
    return await running.result;
  } catch (error) {
    phase.value = undefined;
    if (!stopped) report(failureText(error));
  }
}

async function preview(compress: boolean, start: () => { result: Promise<CompactPlanView>; cancel: () => void }, fromChats: boolean,
  report: (text: string) => void) {
  if (phase.value?.kind === 'busy') return;
  report('');
  const plan = await job('Checking the chats…', start, report);
  if (!plan) return;
  const run = async () => {
    const view = await job('Working… this can take a while.', () => runJob('storage.compact.apply', { keys: plan.keys, compress, chats: fromChats }), report);
    if (view) phase.value = { kind: 'results', compress, view };
    void loadCompacted();
  };
  phase.value = { kind: 'preview', compress, plan, run: () => void run() };
}

/** Rows of the Storage page. */
export const planCompact = (keys: string[], compress: boolean) =>
  preview(compress, () => runJob('storage.compact.plan', { keys, compress }), false, (text) => (problem.value = text));

/** Rows of a chat list, which need no Scan. */
export const planCompactChats = (chats: StorageChatPick[], compress: boolean, report: (text: string) => void) =>
  preview(compress, () => runJob('storage.chats.compact.plan', { chats, compress }), true, report);

const plural = (n: number) => `${n} chat${n === 1 ? '' : 's'}`;

function Skipped({ rows }: { rows: CompactPlanView['skipped'] }) {
  if (!rows.length) return null;
  return (
    <ListView label="Left out" cols="minmax(0,260px) minmax(0,1fr)" head={['File or chat', 'Why']}>
      {rows.map((r) => (
        <Row key={`${r.path}|${r.reason}`} cells={[<span title={r.path}>{r.path.split('\\').pop()}</span>, <span title={r.reason}>{r.reason}</span>]} />
      ))}
    </ListView>
  );
}

export function CompactDialog() {
  const now = phase.value;
  if (!now) return null;
  const close = () => (phase.value = undefined);
  const closeButton = (label: string) => (
    <button type="button" class="btn" autofocus onClick={close}>
      {label}
    </button>
  );
  if (now.kind === 'busy') {
    return (
      <Dialog key="compact-busy" title="Compact" onClose={now.stop}
        actions={
          <button type="button" class="btn" onClick={now.stop}>
            <Icon name="stop" />
            Stop
          </button>
        }
      >
        <p role="status">{now.text}</p>
      </Dialog>
    );
  }
  if (now.kind === 'preview') {
    const { plan, compress } = now;
    return (
      <Dialog key="compact-preview" title={`${verb(compress)} chats`} wide={plan.skipped.length > 0} onClose={close}
        actions={
          <>
            {closeButton(plan.keys.length ? 'Cancel' : 'Close')}
            {plan.keys.length > 0 && (
              <button type="button" class="btn pri" onClick={now.run}>
                {verb(compress)} {plural(plan.keys.length)}
              </button>
            )}
          </>
        }
      >
        <p class="sttext">
          {plural(plan.chats)} picked: {size(plan.logicalBytes)} of files, {size(plan.diskBytes)} on disk now.
        </p>
        {compress && (
          <p class="sttext">
            Only chats not used for 30 days are compacted. {plan.recent} skipped as recent, {plan.locked} as locked. Nothing is lost:
            the files read the same, and Uncompact undoes it.
          </p>
        )}
        {plan.orcaChats > 0 && (
          <p class="sttext">
            {plan.orcaChats} of them {plan.orcaChats === 1 ? 'is an Orca worker\'s chat' : 'are Orca workers\' chats'}: each is released in
            Orca first, or else left alone.
          </p>
        )}
        <Skipped rows={plan.skipped} />
      </Dialog>
    );
  }
  const { view, compress } = now;
  return (
    <Dialog key="compact-results" title={`${verb(compress)}: result`} wide={view.skipped.length > 0} onClose={close} actions={closeButton('Close')}>
      <p class="sttext">
        On disk: {size(view.beforeBytes)} → {size(view.afterBytes)}.{view.cancelled ? ' Stopped before the end.' : ''}
      </p>
      <Skipped rows={view.skipped} />
    </Dialog>
  );
}
