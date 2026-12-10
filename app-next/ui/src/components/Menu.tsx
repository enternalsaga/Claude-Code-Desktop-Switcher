// A menu (the ContextMenuStrip of the mockup), under a button or at the pointer. Arrows, Home and End move; Esc and a click outside close.
import type { ComponentChildren } from 'preact';
import { useEffect, useRef, useState } from 'preact/hooks';
import { Icon, type IconName } from './Icon';

export type MenuItem = {
  label: string;
  icon?: IconName;
  keys?: string;
  /** A second, muted line, e.g. a full path. */
  sub?: string;
  /** Shows a run dot, filled when true. */
  dot?: boolean;
  /** A choice of a group: shows a check mark when true. */
  checked?: boolean;
  /** One of several that can be ticked: choosing it leaves the menu open. */
  stay?: boolean;
  /** Why the entry cannot be used; it stays focusable and says so. */
  disabled?: string;
  onSelect?: () => void;
};

export type MenuEntry = 'separator' | { head: string } | MenuItem;

interface Props {
  label: string;
  class?: string;
  /** Opens above the button instead of below it. */
  up?: boolean;
  /** Aligns with the left edge of the button instead of the right one. */
  left?: boolean;
  /** Placeholder of a box that narrows the entries by their label and second line; left out, there is none. */
  search?: string;
  entries: MenuEntry[];
  children: ComponentChildren;
}

const matches = (entry: MenuEntry, query: string) =>
  !query || (typeof entry === 'object' && 'label' in entry && `${entry.label} ${entry.sub ?? ''}`.toLowerCase().includes(query.toLowerCase()));

const Item = ({ entry, onChoose }: { entry: MenuItem; onChoose: (entry: MenuItem) => void }) => (
  <button
    type="button"
    class={`mi${entry.dot === undefined ? ' np' : ''}`}
    role={entry.checked === undefined ? 'menuitem' : entry.stay ? 'menuitemcheckbox' : 'menuitemradio'}
    aria-checked={entry.checked}
    aria-disabled={entry.disabled ? true : undefined}
    title={entry.disabled ?? entry.sub}
    tabIndex={-1}
    onClick={() => !entry.disabled && onChoose(entry)}
  >
    <span>{entry.checked ? <Icon name="check" /> : entry.icon && <Icon name={entry.icon} />}</span>
    {entry.dot !== undefined && <span class={`dot${entry.dot ? ' run' : ''}`} aria-hidden="true" />}
    <span class="ml-text">
      {entry.label}
      {entry.sub && <small>{entry.sub}</small>}
    </span>
    <span class="k">{entry.keys}</span>
  </button>
);

export function MenuButton({ label, class: className = 'ib bd', up, left, search, entries, children }: Props) {
  const [open, setOpen] = useState(false);
  const [query, setQuery] = useState('');
  const root = useRef<HTMLSpanElement>(null);
  const button = useRef<HTMLButtonElement>(null);
  const items = () => [...root.current!.querySelectorAll<HTMLButtonElement>('[role^="menuitem"]')];

  const close = (refocus: boolean) => {
    setOpen(false);
    setQuery('');
    if (refocus) button.current?.focus();
  };

  useEffect(() => {
    if (!open) return;
    (root.current!.querySelector<HTMLElement>('.menu input') ?? items()[0])?.focus();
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
    // Home and End belong to the text while the search box has the focus
    const typing = document.activeElement instanceof HTMLInputElement;
    const to = { ArrowDown: at + 1, ArrowUp: at < 0 ? -1 : at - 1, Home: typing ? undefined : 0, End: typing ? undefined : all.length - 1 }[e.key];
    if (to !== undefined) all[(to + all.length) % all.length]?.focus();
    else if (e.key === 'Escape') close(true);
    // Tab leaves the menu: close it and let the focus move on
    else if (e.key === 'Tab') return close(false);
    else return;
    e.preventDefault();
    e.stopPropagation();
  };

  const choose = (entry: MenuItem) => {
    if (!entry.stay) close(true);
    entry.onSelect?.();
  };

  return (
    <span class="anc" ref={root} onKeyDown={onKeyDown}>
      <button type="button" ref={button} class={className} aria-haspopup="menu" aria-expanded={open} aria-label={label} title={label} onClick={() => (open ? close(false) : setOpen(true))}>
        {children}
      </button>
      {open && (
        <div class={`menu ${up ? 'up' : 'dn'}${left ? ' l' : ' r'}`} role="menu" aria-label={label}>
          {search && (
            <label class="srch ms2">
              <Icon name="search" />
              <input type="search" placeholder={search} aria-label={search} value={query} onInput={(e) => setQuery(e.currentTarget.value)} />
            </label>
          )}
          {entries.filter((e) => matches(e, query)).map((entry) => {
            if (entry === 'separator') return <div class="ms" role="separator" />;
            if ('head' in entry) return <div class="mh">{entry.head}</div>;
            return <Item entry={entry} onChoose={choose} />;
          })}
        </div>
      )}
    </span>
  );
}

/** A menu at a point of the window; it closes on any choice and gives the focus back to where it was. */
export function PointerMenu({ x, y, label, entries, onClose }: { x: number; y: number; label: string; entries: MenuEntry[]; onClose: () => void }) {
  const box = useRef<HTMLDivElement>(null);
  const items = () => [...box.current!.querySelectorAll<HTMLButtonElement>('[role^="menuitem"]')];

  useEffect(() => {
    const from = document.activeElement as HTMLElement | null;
    items()[0]?.focus();
    const outside = (e: PointerEvent) => !box.current!.contains(e.target as Node) && onClose();
    addEventListener('pointerdown', outside);
    return () => {
      removeEventListener('pointerdown', outside);
      from?.focus();
    };
  }, [x, y]);
  // kept inside the window
  useEffect(() => {
    const el = box.current!;
    el.style.left = `${Math.max(4, Math.min(x, innerWidth - el.offsetWidth - 4))}px`;
    el.style.top = `${Math.max(4, Math.min(y, innerHeight - el.offsetHeight - 4))}px`;
  });

  const onKeyDown = (e: KeyboardEvent) => {
    const all = items();
    const at = all.indexOf(document.activeElement as HTMLButtonElement);
    const to = { ArrowDown: at + 1, ArrowUp: at - 1, Home: 0, End: all.length - 1 }[e.key];
    if (to !== undefined) all[(to + all.length) % all.length]?.focus();
    else if (e.key === 'Escape' || e.key === 'Tab') onClose();
    else return;
    e.preventDefault();
    e.stopPropagation();
  };
  const choose = (entry: MenuItem) => {
    onClose();
    entry.onSelect?.();
  };

  return (
    <div class="menu ptr" role="menu" aria-label={label} ref={box} onKeyDown={onKeyDown}>
      {entries.map((entry) => {
        if (entry === 'separator') return <div class="ms" role="separator" />;
        if ('head' in entry) return <div class="mh">{entry.head}</div>;
        return <Item entry={entry} onChoose={choose} />;
      })}
    </div>
  );
}
