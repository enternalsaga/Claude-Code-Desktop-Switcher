// The band under the page, one line high; there only while there is a notice. The others wait behind "+N".
import type { ComponentChildren } from 'preact';
import { useEffect, useRef, useState } from 'preact/hooks';
import { Icon } from '../components/Icon';
import { noticeSlot } from './noticeSlot';
import { type Notice, notices } from './store';

function Line({ n, live, children }: { n: Notice; live?: boolean; children?: ComponentChildren }) {
  return (
    <div class={`nt ${n.kind}`} role={live ? 'status' : undefined}>
      <Icon name={n.kind === 'ok' ? 'check' : n.kind} />
      <span class="tx" title={n.text}>{n.text}</span>
      {n.action && (
        <button type="button" class="btn" onClick={n.action.run}>
          {n.action.label}
        </button>
      )}
      {n.dismiss && (
        <button type="button" class="ib" aria-label="Dismiss" title="Dismiss" onClick={n.dismiss}>
          <Icon name="x" />
        </button>
      )}
      {children}
    </div>
  );
}

export function Notices() {
  const [open, setOpen] = useState(false);
  const band = useRef<HTMLDivElement>(null);
  const { shown, rest, restUrgent } = noticeSlot(notices.value);
  const listed = open && rest.length > 0;

  // nothing left waiting: the next one to arrive must not reopen the list
  useEffect(() => {
    if (!rest.length) setOpen(false);
  }, [rest.length]);

  useEffect(() => {
    if (!listed) return;
    const outside = (e: PointerEvent) => {
      if (!band.current?.contains(e.target as Node)) setOpen(false);
    };
    // on the way down, so that Esc closes the list and not also the highlight of the page's rows
    const escape = (e: KeyboardEvent) => {
      if (e.key !== 'Escape' || document.querySelector('dialog[open]')) return;
      e.preventDefault();
      e.stopPropagation();
      setOpen(false);
    };
    addEventListener('pointerdown', outside);
    addEventListener('keydown', escape, true);
    return () => {
      removeEventListener('pointerdown', outside);
      removeEventListener('keydown', escape, true);
    };
  }, [listed]);

  if (!shown) return null;
  return (
    <div class="ntband" ref={band}>
      {listed && (
        <div class="ntpop" role="group" aria-label="Other notices">
          {rest.map((n) => <Line key={n.id} n={n} />)}
        </div>
      )}
      <Line key={shown.id} n={shown} live>
        {rest.length > 0 && (
          <button type="button" class={`btn${restUrgent ? ' warn' : ''}`} aria-expanded={listed}
            aria-label={`${rest.length} more ${rest.length === 1 ? 'notice' : 'notices'}`} title="Other notices" onClick={() => setOpen(!listed)}>
            +{rest.length}
          </button>
        )}
      </Line>
    </div>
  );
}
