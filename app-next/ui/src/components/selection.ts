// Picking rows the way Explorer does (UI-26). `select` is pure; the rest reads the order from the rows on screen (data-sel), so a
// range follows the sort and the filter and leaves collapsed children out.
import { useEffect } from 'preact/hooks';

export interface Keys {
  ctrl: boolean;
  shift: boolean;
}

export function select(order: string[], set: Set<string>, anchor: string | undefined, id: string, { ctrl, shift }: Keys) {
  const from = shift && anchor !== undefined ? order.indexOf(anchor) : -1;
  if (from >= 0) {
    const to = order.indexOf(id);
    const range = order.slice(Math.min(from, to), Math.max(from, to) + 1);
    return { set: new Set(ctrl ? [...set, ...range] : range), anchor };
  }
  if (!ctrl) return { set: new Set([id]), anchor: id };
  const next = new Set(set);
  if (!next.delete(id)) next.add(id);
  return { set: next, anchor: id };
}

/** A list that rows are picked in: `list` is the id of its ListView, the set stays in the list's own store. */
export interface Picks {
  list: string;
  set: Set<string>;
  save: (set: Set<string>) => void;
}

const anchors = new Map<string, string>();

/** For a tick made by the checkbox: it counts as a Ctrl click. */
export const anchorAt = (list: string, id: string) => void anchors.set(list, id);

const rowsIn = (list: Element) => [...list.querySelectorAll<HTMLElement>('[data-sel]')].map((row) => row.dataset.sel!);

function pick(id: string, keys: Keys, picks: Picks, list: Element) {
  const next = select(rowsIn(list), picks.set, anchors.get(picks.list), id, keys);
  if (next.anchor !== undefined) anchors.set(picks.list, next.anchor);
  picks.save(next.set);
}

/** A click on a row's body; its checkbox, buttons, links and chevron mean what they meant. */
export function clickRow(e: MouseEvent, id: string, picks: Picks) {
  if ((e.target as Element).closest('input,button,a,.tw')) return;
  // the keys go to the list now, not to a field the pointer left
  const field = document.activeElement as HTMLElement | null;
  if (field?.matches('input,select,textarea')) field.blur();
  pick(id, { ctrl: e.ctrlKey || e.metaKey, shift: e.shiftKey }, picks, (e.currentTarget as Element).closest('.lv')!);
}

/** On a row's mousedown, so that Shift+click selects no text. */
export const noTextSelect = (e: MouseEvent) => {
  if (e.shiftKey) e.preventDefault();
};

/** Shift+Up and Down on a focused row: the focus moves and the range follows. True when it was such a key. */
export function shiftArrow(e: KeyboardEvent, id: string, picks: Picks) {
  if (!e.shiftKey || (e.key !== 'ArrowUp' && e.key !== 'ArrowDown')) return false;
  e.preventDefault();
  const list = (e.currentTarget as Element).closest('.lv')!;
  const rows = [...list.querySelectorAll<HTMLElement>('[data-sel]')];
  const next = rows[rows.findIndex((row) => row.dataset.sel === id) + (e.key === 'ArrowUp' ? -1 : 1)];
  if (!next) return true;
  if (!anchors.has(picks.list)) anchors.set(picks.list, id);
  next.focus();
  pick(next.dataset.sel!, { ctrl: false, shift: true }, picks, list);
  return true;
}

/** Ctrl+A picks every row on screen and Esc none; not while typing, and not while a dialog or menu is open. */
export function useSelectionKeys({ list, save }: Picks) {
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (e.defaultPrevented || document.querySelector('dialog[open],[role=menu]')) return;
      if ((e.target as Element).matches?.('input:not([type=checkbox]),select,textarea')) return;
      const view = document.getElementById(list);
      if (!view) return;
      if (e.key === 'Escape') {
        anchors.delete(list);
        save(new Set());
      } else if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'a') {
        e.preventDefault();
        save(new Set(rowsIn(view)));
      }
    };
    addEventListener('keydown', onKey);
    return () => removeEventListener('keydown', onKey);
  });
}
