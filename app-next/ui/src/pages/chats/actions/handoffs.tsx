// What an Apply says about its transfers: the notes of the ones that ran, and for each handoff its file and the next step,
// which copies the opening prompt and opens the target (Start-HarnessHandoff).
import { signal } from '@preact/signals';
import { BridgeFailure, call, type BatchPlan, type BatchRow } from '../../../bridge';
import { Icon } from '../../../components/Icon';
import { statusText } from '../../../shell/statusText';
import type { Transfer } from './staging';
import { coreName, idsOf, profileName } from './targets';

export interface Handoff {
  key: string;
  title: string;
  /** The target's shell key. */
  to: string;
  /** handoff, or why it became one: provider-mismatch, not-detected. */
  status: string;
  path: string;
  prompt: string;
  url: string | null;
  /** What the last press of the button said. */
  said?: string;
}

export const handoffs = signal<Handoff[]>([]);

/** The handoffs of one Apply join the ones not dismissed yet. */
export const showHandoffs = (next: Handoff[]) => (handoffs.value = [...handoffs.value.filter((h) => !next.some((n) => n.key === h.key)), ...next]);

export const handoffsOf = (approved: BatchPlan, rows: BatchRow[], transfers: Transfer[]): Handoff[] =>
  rows.flatMap((row) => {
    const made = row.status === 'done' && row.transfer?.mode === 'handoff' ? row.transfer : null;
    if (!made) return [];
    const step = approved.steps.find((s) => s.stepId === row.stepId)!;
    const staged = transfers.find((t) => t.id === row.chatId && idsOf(t.from).id === step.profileId);
    if (!staged) return [];
    return [{ key: `${staged.to}|${row.chatId}`, title: staged.title, to: staged.to, status: made.status, path: made.path!, prompt: made.prompt!, url: made.url }];
  });

// Get-HarnessTransferMessage, for what a row of its own has to add
const notes: Record<string, string> = {
  exists: 'already had a chat',
  registered: 'had a chat file already; it is now registered',
  'copied-unregistered': 'got the file, but Codex could not register it: move it again',
};

export const notesOf = (rows: BatchRow[]) =>
  rows.flatMap((row) => {
    const done = row.status === 'done' ? row.transfer : null;
    if (!done) return [];
    if (done.targetNewer) return ['A newer copy was already there, so it was kept'];
    return notes[done.status] ? [`The target ${notes[done.status]}`] : [];
  });

const why: Record<string, string> = {
  'provider-mismatch': 'Its model provider is not set up there, so it cannot be resumed. ',
  'not-detected': 'Codex did not find the Claude session on this computer. ',
};

const change = (key: string, said: string) => (handoffs.value = handoffs.value.map((h) => (h.key === key ? { ...h, said } : h)));

async function open(handoff: Handoff) {
  const { harness, id } = idsOf(handoff.to);
  try {
    const result = await call('harness.handoff', { harness: coreName(harness), profileId: id, prompt: handoff.prompt, url: handoff.url });
    change(handoff.key, result.status === 'failed' ? (result.reason ?? 'It could not be opened.') : 'The opening prompt is on the clipboard: paste it into the new chat.');
  } catch (error) {
    change(handoff.key, error instanceof BridgeFailure ? statusText(error.code, { message: error.message }).text : String(error));
  }
}

export function Handoffs() {
  return (
    <>
      {handoffs.value.map((h) => (
        <div key={h.key} class="msg inf stx" role="status">
          <Icon name="arrowRight" />
          <span class="tx" title={h.path}>
            {why[h.status]}‘{h.title}’ → {profileName(h.to)}: {h.said ?? `handoff written to ${h.path}`}
          </span>
          <button type="button" class="btn" onClick={() => void open(h)}>
            <Icon name="play" />
            Copy prompt and open
          </button>
          <button type="button" class="ib" aria-label="Dismiss" title="Dismiss" onClick={() => (handoffs.value = handoffs.value.filter((x) => x.key !== h.key))}>
            <Icon name="x" />
          </button>
        </div>
      ))}
    </>
  );
}
