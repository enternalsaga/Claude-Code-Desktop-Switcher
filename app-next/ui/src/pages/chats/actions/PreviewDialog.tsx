// What Apply would do, from the plan: one row per staged chat, and which Claude restarts. Nothing is written until Apply here.
import { Dialog } from '../../../components/Dialog';
import { Icon } from '../../../components/Icon';
import { ListView, Row } from '../../../components/ListView';
import type { BatchRow } from '../../../bridge';
import { size } from '../../../shell/format';
import { profileName as queueName } from '../../../shell/queue';
import { offerLabel, pipelineWaits } from '../../../shell/queuePlan';
import { chats } from '../store';
import { apply, dismiss, later, phase } from './apply';
import { reasonText } from './reasons';
import { profileName, staged } from './staging';
import { copyTo } from './moveText';
import { modeWord, uiName, type Mode } from './targets';

function titleOf(row: BatchRow): string {
  const s = staged.value;
  const own = [...s.moves, ...s.parents, ...s.merges.flatMap((m) => m.chats), ...s.archives, ...s.transfers].find((c) => c.id === row.chatId);
  if (own) return own.title;
  // a child that follows a merge is not staged itself
  return Object.values(chats.value).flatMap((p) => p.data?.chats ?? []).find((c) => c.id === row.chatId)?.title ?? row.chatId;
}

function changeOf(row: BatchRow, newer: boolean, targetHarness?: string | null): string {
  const s = staged.value;
  if (row.kind === 'transfer') {
    const harness = uiName(targetHarness!);
    return `Move to ${profileName(harness === 'claude' ? row.profileId : `${harness}|${row.profileId}`)}`;
  }
  if (row.kind === 'move') return copyTo(profileName(row.profileId), row.bytes, size);
  if (row.kind === 'merge' && newer && row.result) return row.chatId === row.result ? 'Keep: the newest of the merge' : 'Merge into the newer: archive';
  if (row.kind === 'merge') return `Merge in ${profileName(row.profileId)}`;
  if (row.kind === 'archive') return `Archive from ${profileName(row.profileId)}`;
  if (row.kind === 'reattach') return 'Move under the merged chat';
  const parent = s.parents.find((p) => p.id === row.chatId);
  // a repair is not staged: its row names the parent
  const under = row.result != null ? row.result && titleOf({ ...row, chatId: row.result }) : parent?.parentId && parent.parentTitle;
  return under ? `Put under ‘${under}’` : 'Make top level';
}

const ready = (row: BatchRow) => row.status === 'would-do';

export function PreviewDialog() {
  const now = phase.value;
  if (now.kind !== 'preview') return null;
  const { rows, willRestart } = now.plan;
  const n = rows.filter(ready).length;
  const waits = pipelineWaits(now.plan, queueName);
  const stepOf = (row: BatchRow) => now.plan.steps.find((x) => x.stepId === row.stepId);
  // a transfer says which way it goes
  // a row that is applied can still carry a note
  const willDo = (row: BatchRow) => reasonText(row.reason) || (!ready(row) ? '' : row.kind === 'transfer' ? modeWord[row.result as Mode] : 'Ready');
  return (
    <Dialog
      title="Apply the staged changes"
      wide
      onClose={dismiss}
      summary={`${n} to apply${rows.length > n ? ` · ${rows.length - n} skipped` : ''}`}
      actions={
        <>
          <button type="button" class="ib bd" aria-label="Cancel" title="Cancel" onClick={dismiss}>
            <Icon name="x" />
          </button>
          {waits.length > 0 && (
            <button type="button" class="btn" onClick={() => void later(now.plan, waits)}>
              <Icon name="clock" />
              {offerLabel(waits)}
            </button>
          )}
          <button type="button" class="btn pri" disabled={!n} onClick={() => void apply(now.plan)}>
            <Icon name="check" />
            {willRestart.length ? `Apply (restarts ${willRestart.map(profileName).join(' and ')})` : 'Apply'}
          </button>
        </>
      }
    >
      <ListView label="Staged changes" cols="minmax(0,1fr) 210px 290px" head={['Chat', 'Change', 'Will do']}>
        {rows.map((row) => (
          <Row
            key={`${row.stepId}|${row.kind}|${row.chatId}`}
            class={ready(row) ? undefined : 'mu'}
            cells={[titleOf(row), changeOf(row, stepOf(row)?.mode === 'newer', stepOf(row)?.targetHarness), <span title={willDo(row)}>{willDo(row)}</span>]}
          />
        ))}
      </ListView>
      {rows.some((r) => r.reason === 'needs-archive-target') && (
        <div class="msg inf">
          <Icon name="warn" />
          <span class="tx">{reasonText('needs-archive-target')}.</span>
        </div>
      )}
      {rows.some((r) => r.reason === 'close-first') && (
        <div class="msg inf">
          <Icon name="warn" />
          <span class="tx">{reasonText('close-first')}. What is not moved stays staged.</span>
        </div>
      )}
      {willRestart.map((id) => (
        <div class="msg inf">
          <Icon name="warn" />
          <span class="tx">‘{profileName(id)}’ is running: it will restart. It closes, the changes run, and it opens again.</span>
        </div>
      ))}
    </Dialog>
  );
}
