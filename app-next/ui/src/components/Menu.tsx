// A button that opens a menu (the ContextMenuStrip of the mockup). Arrows, Home and End move; Esc and a click outside close.
import type { ComponentChildren } from 'preact';
import { useEffect, useRef, useState } from 'preact/hooks';
import { Icon, type IconName } from './Icon';

export type MenuEntry =
  | 'separator'
  | { head: string }
  | {
      label: string;
      icon?: IconName;
      keys?: string;
      /** A choice of a group: shows a check mark when true. */
      checked?: boolean;
      /** Why the entry cannot be used; it stays focusable and says so. */
      disabled?: string;
      onSelect?: () => void;
    };

interface Props {
  label: string;
  class?: string;
  /** Opens above the button instead of below it. */
  up?: boolean;
  /** Aligns with the left edge of the button instead of the right one. */
  left?: boolean;
  entries: MenuEntry[];
  children: ComponentChildren;
}

export function MenuButton({ label, class: className = 'ib bd', up, left, entries, children }: Props) {
  const [open, setOpen] = useState(false);
  const root = useRef<HTMLSpanElement>(null);
  const button = useRef<HTMLButtonElement>(null);
  const items = () => [...root.current!.querySelectorAll<HTMLButtonElement>('[role^="menuitem"]')];

  const close = (refocus: boolean) => {
    setOpen(false);
    if (refocus) button.current?.focus();
  };

  useEffect(() => {
    if (!open) return;
    items()[0]?.focus();
    const outside = (e: PointerEvent) => {
      if (!root.current?.contains(e.target as Node)) close(false);
    };
    addEventListener('pointerdown', outside);
    return () => removeEventListener('pointerdown', outside);
  }, [open]);

  const onKeyDown = (e: KeyboardEvent) => {
    if (!open) return;
    const all = items();
    const at = all.indexOf(document.activeElement as HTMLButtonElement);
    const to = { ArrowDown: at + 1, ArrowUp: at - 1, Home: 0, End: all.length - 1 }[e.key];
    if (to !== undefined) all[(to + all.length) % all.length]?.focus();
    else if (e.key === 'Escape') close(true);
    // Tab leaves the menu: close it and let the focus move on
    else if (e.key === 'Tab') return close(false);
    else return;
    e.preventDefault();
    e.stopPropagation();
  };

  return (
    <span class="anc" ref={root} onKeyDown={onKeyDown}>
      <button type="button" ref={button} class={className} aria-haspopup="menu" aria-expanded={open} aria-label={label} title={label} onClick={() => setOpen(!open)}>
        {children}
      </button>
      {open && (
        <div class={`menu ${up ? 'up' : 'dn'}${left ? ' l' : ' r'}`} role="menu" aria-label={label}>
          {entries.map((entry) => {
            if (entry === 'separator') return <div class="ms" role="separator" />;
            if ('head' in entry) return <div class="mh">{entry.head}</div>;
            return (
              <button
                type="button"
                class="mi np"
                role={entry.checked === undefined ? 'menuitem' : 'menuitemradio'}
                aria-checked={entry.checked}
                aria-disabled={entry.disabled ? true : undefined}
                title={entry.disabled}
                tabIndex={-1}
                onClick={() => {
                  if (entry.disabled) return;
                  close(true);
                  entry.onSelect?.();
                }}
              >
                <span>{entry.checked ? <Icon name="check" /> : entry.icon && <Icon name={entry.icon} />}</span>
                <span>{entry.label}</span>
                <span class="k">{entry.keys}</span>
              </button>
            );
          })}
        </div>
      )}
    </span>
  );
}
