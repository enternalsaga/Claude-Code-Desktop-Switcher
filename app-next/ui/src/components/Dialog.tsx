// A modal dialog without a title bar close box (ControlBox = false in the mockup): the footer holds Close. The native <dialog>
// keeps the focus inside, makes the rest inert, gives the focus back and closes on Esc.
import type { ComponentChildren } from 'preact';
import { useEffect, useRef } from 'preact/hooks';

interface Props {
  title: string;
  wide?: boolean;
  /** Left of the footer. */
  summary?: ComponentChildren;
  /** Buttons of the footer, the primary one last. */
  actions: ComponentChildren;
  onClose: () => void;
  children: ComponentChildren;
}

/** Mounted = open; the owner removes it in onClose. */
export function Dialog({ title, wide, summary, actions, onClose, children }: Props) {
  const ref = useRef<HTMLDialogElement>(null);
  useEffect(() => ref.current!.showModal(), []);
  return (
    <dialog
      ref={ref}
      class={`dlg${wide ? ' wide' : ''}`}
      aria-label={title}
      onCancel={(e) => {
        e.preventDefault();
        onClose();
      }}
    >
      <div class="dt">{title}</div>
      <div class="db">{children}</div>
      <div class="df">
        <span class="sum">{summary}</span>
        {actions}
      </div>
    </dialog>
  );
}
