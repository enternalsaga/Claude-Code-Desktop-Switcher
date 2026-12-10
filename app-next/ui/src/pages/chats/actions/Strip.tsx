// The one strip over the list: what is staged with Apply (N) / Discard, the progress of an Apply, and how it ended (sc04, sc23, sc24).
import { Icon } from '../../../components/Icon';
import { dismiss, phase, plan } from './apply';
import { Handoffs } from './handoffs';
import { count, discard, staged, summaryOf } from './staging';

function Discard({ disabled }: { disabled?: boolean }) {
  return (
    <button
      type="button"
      class="btn"
      disabled={disabled}
      onClick={() => {
        discard();
        dismiss();
      }}
    >
      <Icon name="x" />
      Discard
    </button>
  );
}

function Ended({ ok, text, retry }: { ok: boolean; text: string; retry?: boolean }) {
  return (
    <div class={`msg stx ${ok ? 'ok' : 'err'}`} role={ok ? 'status' : 'alert'}>
      <Icon name={ok ? 'check' : 'warn'} />
      <span class="tx">{text}</span>
      {retry && (
        <button type="button" class="btn" onClick={() => void plan()}>
          <Icon name="refresh" />
          Retry
        </button>
      )}
      <button type="button" class="ib" aria-label="Dismiss" title="Dismiss" onClick={dismiss}>
        <Icon name="x" />
      </button>
    </div>
  );
}

export function Strip() {
  const now = phase.value;
  const s = staged.value;
  const n = count(s);

  if (now.kind === 'applying') {
    return (
      <div class="stg" role="status">
        <Icon name="refresh" />
        <span class="tx">{now.text}</span>
        <span class="pbar">
          <i style={{ width: `${now.total ? (100 * (now.done + 0.5)) / (now.total + 0.5) : 0}%` }} />
        </span>
        <button type="button" class="btn pri" disabled>
          <Icon name="check" />
          Apply ({n})
        </button>
        <Discard disabled />
      </div>
    );
  }
  if (now.kind === 'refused' && n > 0) {
    return (
      <>
        <Handoffs />
        <div class="msg err stx" role="alert">
          <Icon name="warn" />
          <span class="tx">
            ‘{now.names}’ did not quit, so nothing was changed. The changes stay staged. Stop its stuck processes from the profile ⋯ menu, then retry.
          </span>
          <button type="button" class="btn" onClick={() => void plan()}>
            <Icon name="refresh" />
            Retry
          </button>
          <Discard />
        </div>
      </>
    );
  }
  return (
    <>
      {now.kind === 'result' && <Ended ok={now.ok} text={now.text} retry={now.retry && n > 0} />}
      <Handoffs />
      {n > 0 && (
        <div class="stg" role="status">
          <Icon name="check" />
          <span class="tx">{summaryOf(s)}</span>
          <button type="button" class="btn pri" disabled={now.kind === 'planning'} onClick={() => void plan()}>
            <Icon name="check" />
            Apply ({n})
          </button>
          <Discard disabled={now.kind === 'planning'} />
        </div>
      )}
    </>
  );
}

