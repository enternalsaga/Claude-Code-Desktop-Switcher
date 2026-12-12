// The write buttons of sc09 (and Clear, S18) and their dialogs. Archive… is the one filled button; Delete… sits apart at the right edge (D10).
import { useState } from 'preact/hooks';
import type { StoragePlanView, StorageTargetOptions } from '../../../bridge';
import { Dialog } from '../../../components/Dialog';
import { Icon, type IconName } from '../../../components/Icon';
import { ListView, Row } from '../../../components/ListView';
import { offerLabel, storageWaits } from '../../../shell/queuePlan';
import { CompactDialog } from '../Compact';
import { ticked } from '../store';
import { browseFolder, chooseTarget, dismiss, openSummary, phase, planArchived, planLive, saveTarget, selected, type LiveAction } from './store';
import './actions.css';

function Act({ action, icon, label, primary, danger, children }: { action: LiveAction; icon: IconName; label: string; primary?: boolean; danger?: boolean; children?: never }) {
  return (
    <button type="button" class={`btn${primary ? ' pri' : ''}${danger ? ' dng stend' : ''}`} disabled={!ticked.value.size} onClick={() => void planLive(action)}>
      <Icon name={icon} />
      {label}
    </button>
  );
}

/** Archive, Trim, Clear and Summarize; <paramref> is what sits between them and Delete. */
export function LiveActions({ children }: { children: preact.ComponentChildren }) {
  return (
    <>
      <Act action="archive" icon="archive" label="Archive…" primary />
      <Act action="trim" icon="scissors" label="Trim…" />
      <Act action="clear" icon="eraser" label="Clear…" />
      <Act action="summarize" icon="lines" label="Summarize…" />
      {children}
      <Act action="delete" icon="trash" label="Delete…" danger />
    </>
  );
}

export function ArchivedActions() {
  const row = selected.value;
  const own = row && (row.source === 'local' || row.source === 'drive');
  return (
    <>
      <button type="button" class="btn pri" disabled={!row} onClick={() => void planArchived('restore')}>
        <Icon name="pull" />
        Restore…
      </button>
      <button type="button" class="btn" disabled={row?.source !== 'local'} onClick={() => void openSummary()}>
        <Icon name="lines" />
        Open summary
      </button>
      <button type="button" class="btn dng stend" disabled={!own} title={row && !own ? 'Only the machine that owns this archive deletes it' : undefined}
        onClick={() => void planArchived('delete-archive')}>
        <Icon name="trash" />
        Delete archive…
      </button>
    </>
  );
}

export function ChangeTarget() {
  return (
    <button type="button" class="btn" onClick={() => void chooseTarget()}>
      <Icon name="folder" />
      Change…
    </button>
  );
}

function TargetDialog({ options, error }: { options: StorageTargetOptions; error: string }) {
  const [kind, setKind] = useState<'local' | 'drive'>(options.kind === 'drive' ? 'drive' : 'local');
  const [path, setPath] = useState(options.path);
  return (
    <Dialog
      title="Where should archives go?"
      onClose={dismiss}
      actions={
        <>
          <button type="button" class="btn" onClick={dismiss}>
            Cancel
          </button>
          <button type="button" class="btn pri" disabled={kind === 'local' && !path.trim()} onClick={() => void saveTarget(kind, kind === 'local' ? path : '')}>
            OK
          </button>
        </>
      }
    >
      <label class="stopt">
        <input type="radio" name="sttarget" checked={kind === 'local'} onChange={() => setKind('local')} />
        A folder on this computer or a network share
      </label>
      <div class="stfolder">
        <input class="stpath" type="text" aria-label="Archive folder" placeholder="D:\Archive\Chats" value={path} disabled={kind !== 'local'} onInput={(e) => setPath(e.currentTarget.value)} />
        <button type="button" class="btn" disabled={kind !== 'local'} onClick={() => void browseFolder(path).then((picked) => picked && setPath(picked))}>
          <Icon name="folder" />
          Browse…
        </button>
      </div>
      {options.drive && (
        <label class="stopt">
          <input type="radio" name="sttarget" checked={kind === 'drive'} onChange={() => setKind('drive')} />
          Google Drive (encrypted)
        </label>
      )}
      {error && (
        <div class="msg err" role="alert">
          <Icon name="warn" />
          <span class="tx">{error}</span>
        </div>
      )}
    </Dialog>
  );
}

/** What each ticked chat frees; one that Clear cannot take is greyed, with why. */
function ClearList({ plan }: { plan: StoragePlanView }) {
  return (
    <ListView label="Chats to clear" cols="minmax(0,220px) minmax(0,1fr)" head={['Session', 'Frees']}>
      {plan.rows.map((r) => (
        <Row key={r.key} cells={[<span title={r.title}>{r.title}</span>, r.note]} />
      ))}
      {plan.blocked.map((r) => (
        <Row key={r.key} class="mu" cells={[<span title={r.title}>{r.title}</span>, <span title={r.reason}>{r.reason}</span>]} />
      ))}
    </ListView>
  );
}

const statusName: Record<string, string> = { done: 'Done', skipped: 'Skipped', failed: 'Failed' };

export function ActionDialogs() {
  const now = phase.value;
  if (!now) return <CompactDialog />;
  if (now.kind === 'target') return <TargetDialog options={now.options} error={now.error} />;
  if (now.kind === 'busy') {
    const stop = () => now.stop?.();
    return (
      <Dialog
        key="busy"
        title="Storage"
        onClose={stop}
        actions={
          <button type="button" class="btn" disabled={!now.stop} onClick={stop}>
            <Icon name="stop" />
            Stop
          </button>
        }
      >
        <p role="status">{now.total ? `${now.text} ${now.done} of ${now.total}` : now.text}</p>
      </Dialog>
    );
  }
  if (now.kind === 'confirm') {
    const { plan, run, later } = now;
    const waits = storageWaits(plan);
    const danger = plan.ok.startsWith('Delete');
    return (
      <Dialog
        key="confirm"
        title={plan.title}
        wide={now.list}
        onClose={dismiss}
        actions={
          <>
            {/* Cancel is the default: it has the focus */}
            <button type="button" class="btn" autofocus onClick={dismiss}>
              {plan.rows.length ? 'Cancel' : 'Close'}
            </button>
            {waits.chats.length > 0 && (
              <button type="button" class="btn" onClick={later}>
                <Icon name="clock" />
                {offerLabel(waits.profiles)} ({waits.chats.length})
              </button>
            )}
            {plan.rows.length > 0 && (
              <button type="button" class={`btn${danger ? ' dng' : ' pri'}`} onClick={run}>
                {plan.ok}
              </button>
            )}
          </>
        }
      >
        <p class="sttext">{plan.text}</p>
        {plan.waitText && <p class="sttext">{plan.waitText}</p>}
        {now.list && <ClearList plan={plan} />}
      </Dialog>
    );
  }
  return (
    <Dialog
      key="results"
      title={now.title}
      wide
      onClose={dismiss}
      actions={
        <button type="button" class="btn" onClick={dismiss}>
          Close
        </button>
      }
    >
      <ListView label="Results" cols="minmax(0,260px) 80px minmax(0,1fr)" head={['Session', 'Result', 'Why']}>
        {now.view.results.map((r) => (
          <Row key={r.key} cells={[r.title, statusName[r.status] ?? r.status, <span title={r.reason}>{r.reason}</span>]} />
        ))}
      </ListView>
    </Dialog>
  );
}
