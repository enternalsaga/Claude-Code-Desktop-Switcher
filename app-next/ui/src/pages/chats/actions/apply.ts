// Apply: plan (reads only) -> preview -> apply as a job with progress. What did not run stays staged.
import { signal } from '@preact/signals';
import { BridgeFailure, runJob, type BatchPlan, type BatchResult, type BatchRow, type ChatStep, type QueueProfile } from '../../../bridge';
import { statusText } from '../../../shell/statusText';
import { runWhenClosed } from '../../../shell/queue';
import { refresh } from '../../../shell/store';
import { refreshChats, stateOf } from '../store';
import { allId } from '../all';
import { size } from '../../../shell/format';
import { copiedText } from './moveText';
import { reasonText } from './reasons';
import { handoffsOf, notesOf, showHandoffs } from './handoffs';
import { idsOf, profileName, uiName } from './targets';
import { copied, count, keepOnly, staged, stepsOf, type Staged } from './staging';

export type Phase =
  | { kind: 'idle' }
  | { kind: 'planning' }
  | { kind: 'preview'; plan: BatchPlan }
  | { kind: 'applying'; done: number; total: number; text: string }
  /** The profile did not quit: nothing was written and everything stays staged. */
  | { kind: 'refused'; names: string }
  | { kind: 'result'; ok: boolean; text: string; retry?: boolean };

export const phase = signal<Phase>({ kind: 'idle' });
export const busy = () => phase.value.kind === 'planning' || phase.value.kind === 'applying';

const idle = () => (phase.value = { kind: 'idle' });
export const dismiss = idle;

function failed(error: unknown) {
  const text = error instanceof BridgeFailure ? statusText(error.code, { message: error.message }).text : String(error);
  phase.value = { kind: 'result', ok: false, text };
}

/** The staged entries the preview was made from: only these may leave the strip. */
let planned: Staged;

/** `only`: a step that is not staged; what is staged then stays as it is, whatever this one does. */
export async function plan(only?: ChatStep) {
  if (busy()) return;
  phase.value = { kind: 'planning' };
  try {
    planned = only ? { moves: [], parents: [], merges: [], archives: [], transfers: [] } : staged.value;
    const result = await runJob('chats.pipeline.plan', { steps: only ? [only] : stepsOf(planned) }).result;
    phase.value = only && !result.rows.length ? { kind: 'result', ok: true, text: 'Nothing to repair.' } : { kind: 'preview', plan: result };
  } catch (error) {
    failed(error);
  }
}

/** UI-57B: every chat of the profile that the old parent link hides is put under the chat it names (the plan finds them). */
export const repairHidden = (profileId: string) => plan({
  stepId: 'repair-0', kind: 'repair-hidden', chatIds: [], profileId, targetProfileId: null, targetParentId: null,
  parentId: null, mode: null, title: null, sourceHarness: null, targetHarness: null,
});

/** UI-43: the approved plan, run once the profiles are closed; what it takes along leaves the strip. */
export async function later(approved: BatchPlan, profiles: QueueProfile[]) {
  if (busy()) return;
  const n = approved.rows.filter((r) => r.status === 'would-do' || r.reason === 'close-first').length;
  if (!(await runWhenClosed({ title: `${n} staged change${n === 1 ? '' : 's'}`, profiles, plan: approved }))) return;
  staged.value = remaining(staged.value, approved, approved.rows.filter((r) => r.reason !== 'close-first'));
  idle();
}

// a row that did not run keeps its chat staged
const waits = (r: BatchRow) => r.status === 'failed' || r.status === 'not-run' || r.reason === 'did-not-quit' || r.reason === 'profile-running' || r.reason === 'close-first';

function remaining(s: Staged, approved: BatchPlan, rows: BatchRow[]): Staged {
  const left = rows.filter(waits).map((r) => ({ id: r.chatId, step: approved.steps.find((x) => x.stepId === r.stepId)! }));
  const has = (kind: string, id: string, profile: string) => left.some((l) => l.step.kind === kind && l.id === id && l.step.profileId === profile);
  // what was staged after the plan was asked for is not in it and stays
  return {
    moves: s.moves.filter((m) => !planned.moves.includes(m) || has('move', m.id, m.from)),
    parents: s.parents.filter((p) => !planned.parents.includes(p) || has('reparent', p.id, p.profileId)),
    merges: s.merges.filter((m) => !planned.merges.includes(m) || m.chats.some((c) => has('merge', c.id, m.profileId))),
    archives: s.archives.filter((a) => !planned.archives.includes(a) || has('archive', a.id, a.profileId)),
    transfers: s.transfers.filter((t) => !planned.transfers.includes(t) || has('transfer', t.id, idsOf(t.from).id)),
  };
}

const verbs: Record<string, string> = { move: 'copied', reparent: 're-parented', merge: 'merged', archive: 'archived', transfer: 'moved' };

function summary(result: BatchResult, closeFirst: string[]): { ok: boolean; text: string; retry: boolean } {
  const own = result.rows.filter((r) => r.kind in verbs);
  const done = Object.entries(verbs)
    .map(([kind, verb]) => [own.filter((r) => r.kind === kind && r.status === 'done' && r.transfer?.mode !== 'handoff').length, verb] as const)
    .filter(([n]) => n)
    // a move writes only the records: it says how big they are, and that the transcripts stay shared
    .map(([n, verb]) => (verb === 'copied' ? copiedText(n, own.filter((r) => r.kind === 'move' && r.status === 'done').reduce((sum, r) => sum + r.bytes, 0), size) : `${n} ${verb}`));
  const handed = own.filter((r) => r.status === 'done' && r.transfer?.mode === 'handoff').length;
  if (handed) done.push(`${handed} handed off`);
  const rest = result.rows.filter((r) => r.status !== 'done' && r.status !== 'superseded');
  const why = [...new Set([...rest, ...result.rows.filter((r) => r.status === 'done' && r.reason)].map((r) => reasonText(r.reason)).filter(Boolean))];
  const parts = [done.length ? done.join(', ') : 'Nothing was changed'];
  if (rest.length) parts.push(`${rest.length} not applied: ${why.join('; ')}`);
  else if (why.length) parts.push(why.join('; '));
  parts.push(...new Set(notesOf(result.rows)));
  if (closeFirst.length) parts.push(`close ${closeFirst.join(', ')}, then Retry`);
  if (result.notReopened.length) parts.push(`could not reopen ${result.notReopened.map(profileName).join(', ')}`);
  // a handoff only writes new files
  if (done.length > (handed ? 1 : 0)) parts.push('replaced files were backed up first');
  return { ok: !rest.length && !result.notReopened.length, text: `${parts.join('. ')}.`, retry: closeFirst.length > 0 };
}

// the list a row wrote to: a transfer names its target's app in the step
const listOf = (approved: BatchPlan, row: BatchRow) => {
  const harness = uiName(approved.steps.find((s) => s.stepId === row.stepId)?.targetHarness ?? 'claude');
  return harness === 'claude' ? row.profileId : `${harness}|${row.profileId}`;
};

function finish(approved: BatchPlan, result: BatchResult) {
  const stuck = [...new Set(result.rows.filter((r) => r.reason === 'did-not-quit').map((r) => r.profileId))];
  showHandoffs(handoffsOf(approved, result.rows, planned.transfers));
  keepOnly(remaining(staged.value, approved, result.rows));
  const closeFirst = [...new Set(result.rows.filter((r) => r.reason === 'close-first').map((r) => profileName(listOf(approved, r))))];
  copied.value = Object.fromEntries(
    result.rows
      .filter((r) => r.kind === 'move' && r.status === 'done')
      .map((r) => [`${approved.steps.find((s) => s.stepId === r.stepId)!.profileId}|${r.chatId}`, r.profileId]),
  );
  phase.value = stuck.length && count(planned) ? { kind: 'refused', names: stuck.map(profileName).join(', ') } : { kind: 'result', ...summary(result, closeFirst) };
}

export async function apply(approved: BatchPlan) {
  if (busy()) return;
  const show = (done: number, total: number, text: string) => (phase.value = { kind: 'applying', done, total, text });
  show(0, approved.steps.length, 'Applying…');
  try {
    const result = await runJob('chats.pipeline.apply', { plan: approved }, (p) => show(p.done, p.total, p.text)).result;
    finish(approved, result);
    // the lists of every profile that was written to are read again
    const written = [...new Set(result.rows.filter((r) => r.status === 'done').map((r) => listOf(approved, r)))];
    // and the merged list of their app, once it has been opened
    const merged = [...new Set(written.map((id) => allId(idsOf(id).harness)))].filter((id) => stateOf(id).data);
    for (const id of [...written, ...merged]) void refreshChats(id, true);
    void refresh();
  } catch (error) {
    failed(error);
  }
}
