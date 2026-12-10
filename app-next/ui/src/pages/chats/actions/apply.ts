// Apply: plan (reads only) -> preview -> apply as a job with progress. What did not run stays staged.
import { signal } from '@preact/signals';
import { BridgeFailure, runJob, type BatchPlan, type BatchResult, type BatchRow } from '../../../bridge';
import { statusText } from '../../../shell/statusText';
import { refresh } from '../../../shell/store';
import { refreshChats } from '../store';
import { reasonText } from './reasons';
import { copied, keepOnly, profileName, staged, stepsOf, type Staged } from './staging';

export type Phase =
  | { kind: 'idle' }
  | { kind: 'planning' }
  | { kind: 'preview'; plan: BatchPlan }
  | { kind: 'applying'; done: number; total: number; text: string }
  /** The profile did not quit: nothing was written and everything stays staged. */
  | { kind: 'refused'; names: string }
  | { kind: 'result'; ok: boolean; text: string };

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

export async function plan() {
  if (busy()) return;
  phase.value = { kind: 'planning' };
  try {
    planned = staged.value;
    const result = await runJob('chats.pipeline.plan', { steps: stepsOf(planned) }).result;
    phase.value = { kind: 'preview', plan: result };
  } catch (error) {
    failed(error);
  }
}

// a row that did not run keeps its chat staged
const waits = (r: BatchRow) => r.status === 'failed' || r.status === 'not-run' || r.reason === 'did-not-quit' || r.reason === 'profile-running';

function remaining(s: Staged, approved: BatchPlan, rows: BatchRow[]): Staged {
  const left = rows.filter(waits).map((r) => ({ id: r.chatId, step: approved.steps.find((x) => x.stepId === r.stepId)! }));
  const has = (kind: string, id: string, profile: string) => left.some((l) => l.step.kind === kind && l.id === id && l.step.profileId === profile);
  // what was staged after the plan was asked for is not in it and stays
  return {
    moves: s.moves.filter((m) => !planned.moves.includes(m) || has('move', m.id, m.from)),
    parents: s.parents.filter((p) => !planned.parents.includes(p) || has('reparent', p.id, p.profileId)),
    merges: s.merges.filter((m) => !planned.merges.includes(m) || m.chats.some((c) => has('merge', c.id, m.profileId))),
    archives: s.archives.filter((a) => !planned.archives.includes(a) || has('archive', a.id, a.profileId)),
  };
}

const verbs: Record<string, string> = { move: 'copied', reparent: 're-parented', merge: 'merged', archive: 'archived' };

function summary(result: BatchResult): { ok: boolean; text: string } {
  const own = result.rows.filter((r) => r.kind in verbs);
  const done = Object.entries(verbs)
    .map(([kind, verb]) => [own.filter((r) => r.kind === kind && r.status === 'done').length, verb] as const)
    .filter(([n]) => n)
    .map(([n, verb]) => `${n} ${verb}`);
  const rest = result.rows.filter((r) => r.status !== 'done' && r.status !== 'superseded');
  const why = [...new Set([...rest, ...result.rows.filter((r) => r.status === 'done' && r.reason)].map((r) => reasonText(r.reason)).filter(Boolean))];
  const parts = [done.length ? done.join(', ') : 'Nothing was changed'];
  if (rest.length) parts.push(`${rest.length} not applied: ${why.join('; ')}`);
  else if (why.length) parts.push(why.join('; '));
  if (result.notReopened.length) parts.push(`could not reopen ${result.notReopened.map(profileName).join(', ')}`);
  if (done.length) parts.push('replaced files were backed up first');
  return { ok: !rest.length && !result.notReopened.length, text: `${parts.join('. ')}.` };
}

function finish(approved: BatchPlan, result: BatchResult) {
  const stuck = [...new Set(result.rows.filter((r) => r.reason === 'did-not-quit').map((r) => r.profileId))];
  keepOnly(remaining(staged.value, approved, result.rows));
  copied.value = Object.fromEntries(
    result.rows
      .filter((r) => r.kind === 'move' && r.status === 'done')
      .map((r) => [`${approved.steps.find((s) => s.stepId === r.stepId)!.profileId}|${r.chatId}`, r.profileId]),
  );
  phase.value = stuck.length ? { kind: 'refused', names: stuck.map(profileName).join(', ') } : { kind: 'result', ...summary(result) };
}

export async function apply(approved: BatchPlan) {
  if (busy()) return;
  const show = (done: number, total: number, text: string) => (phase.value = { kind: 'applying', done, total, text });
  show(0, approved.steps.length, 'Applying…');
  try {
    const result = await runJob('chats.pipeline.apply', { plan: approved }, (p) => show(p.done, p.total, p.text)).result;
    finish(approved, result);
    // the lists of every profile that was written to are read again
    for (const id of new Set(result.rows.filter((r) => r.status === 'done').map((r) => r.profileId))) void refreshChats(id);
    void refresh();
  } catch (error) {
    failed(error);
  }
}
