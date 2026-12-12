// Picking rows in two layers (UI-30). A click on a row highlights it (Ctrl and Shift as in Explorer), which no action reads.
// Only a checkbox changes the ticks, for the highlighted rows together; a tick stays whatever the filter hides. The first
// functions are pure; the rest reads the order from the rows on screen (data-sel), so a range follows the sort and the
// filter, and a box never changes a row that is out of sight.
import { signal } from '@preact/signals';
import { useEffect, useLayoutEffect } from 'preact/hooks';

export interface Keys {
  ctrl: boolean;
  shift: boolean;
}

/** The highlight after a click on `id`. */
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

const setTo = (ticks: Set<string>, rows: string[], on: boolean) => {
  const next = new Set(ticks);
  for (const row of rows) {
    if (on) next.add(row);
    else next.delete(row);
  }
  return next;
};

/** The ticks after the box of `id`: it toggles, and the other highlighted rows follow when it is one of them. */
export const tickRows = (ticks: Set<string>, highlighted: string[], id: string) =>
  setTo(ticks, highlighted.includes(id) ? highlighted : [id], !ticks.has(id));

/** Enter or Space on the focused row: the highlighted rows, or that row when none is. */
export function keyTicks(ticks: Set<string>, highlighted: string[], id: string) {
  const rows = highlighted.length ? highlighted : [id];
  return setTo(ticks, rows, rows.includes(id) ? !ticks.has(id) : !rows.every((row) => ticks.has(row)));
}

/** How many ticked rows are not among those the filter lets through. */
export function hiddenOf(set: Set<string>, shown: Iterable<string>) {
  const there = new Set(shown);
  return [...set].filter((id) => !there.has(id)).length;
}

export const tickedText = (count: number, hidden: number) => `${count} ticked${hidden ? ` (${hidden} hidden by the filter)` : ''}`;

/** The rows a drag of `id` takes (UI-46): the highlight when `id` is in one of 2 or more rows, else the ticks when `id` is ticked, else `id`. Only `rows` count. */
export function dragGroup(rows: string[], highlighted: string[], ticks: Set<string>, id: string) {
  const lit = rows.filter((row) => highlighted.includes(row));
  if (lit.length > 1 && lit.includes(id)) return { ids: lit, by: 'highlight' as const };
  if (ticks.has(id)) return { ids: rows.filter((row) => ticks.has(row)), by: 'ticks' as const };
  return { ids: [id], by: 'row' as const };
}

/** A list that rows are picked in: `list` is the id of its ListView, the ticks stay in the list's own store. */
export interface Picks {
  list: string;
  set: Set<string>;
  save: (set: Set<string>) => void;
}

const highlights = signal<Record<string, Set<string>>>({});
const anchors = new Map<string, string>();

export const lit = (list: string, id: string) => !!highlights.value[list]?.has(id);

export const highlight = (list: string, set: Set<string>) => void (highlights.value = { ...highlights.peek(), [list]: set });

const views = new Map<string, string>();

/** `view` names what the list shows (filter, search, sort, folded groups): when it changes the highlight goes, ticks stay. */
export function seeView(list: string, view: string) {
  if (views.get(list) === view) return;
  views.set(list, view);
  anchors.delete(list);
  if (highlights.peek()[list]?.size) highlight(list, new Set());
}

const rowsIn = (list: Element) => [...list.querySelectorAll<HTMLElement>('[data-sel]')].map((row) => row.dataset.sel!);

const listOf = (e: Event) => (e.currentTarget as Element).closest('.lv')!;

// the highlighted rows that are on screen
const litIn = (list: string, view: Element) => rowsIn(view).filter((id) => highlights.peek()[list]?.has(id));

/** The highlighted rows of list `list` that are on screen, in the order shown. */
export const litRows = (list: string) => {
  const view = document.getElementById(list);
  return view ? litIn(list, view) : [];
};

/** Ends the highlight of `list` (after a drag took it). */
export const dropHighlight = (list: string) => {
  anchors.delete(list);
  highlight(list, new Set());
};

function point(list: string, view: Element, id: string, keys: Keys) {
  const next = select(rowsIn(view), highlights.peek()[list] ?? new Set(), anchors.get(list), id, keys);
  if (next.anchor !== undefined) anchors.set(list, next.anchor);
  highlight(list, next.set);
}

/** A click on a row's body; its checkbox, buttons, links and chevron mean what they meant. */
export function clickRow(e: MouseEvent, id: string, list: string) {
  if ((e.target as Element).closest('input,button,a,.tw')) return;
  // the keys go to the list now, not to a field the pointer left
  const field = document.activeElement as HTMLElement | null;
  if (field?.matches('input,select,textarea')) field.blur();
  point(list, listOf(e), id, { ctrl: e.ctrlKey || e.metaKey, shift: e.shiftKey });
}

/** The onChange of a row's checkbox. */
export const tickBox = (e: Event, id: string, { list, set, save }: Picks) => save(tickRows(set, litIn(list, listOf(e)), id));

/** On a row's mousedown, so that Shift+click selects no text. */
export const noTextSelect = (e: MouseEvent) => {
  if (e.shiftKey) e.preventDefault();
};

/** The keys of a focused row: Enter and Space tick, Shift+Up and Down move the focus and stretch the highlight. */
export function rowKeys(e: KeyboardEvent, id: string, { list, set, save }: Picks) {
  if ((e.target as Element).closest('input,button,a')) return;
  const view = listOf(e);
  if (e.key === 'Enter' || e.key === ' ') {
    e.preventDefault();
    save(keyTicks(set, litIn(list, view), id));
  } else if (e.shiftKey && (e.key === 'ArrowUp' || e.key === 'ArrowDown')) {
    e.preventDefault();
    const rows = [...view.querySelectorAll<HTMLElement>('[data-sel]')];
    const next = rows[rows.findIndex((row) => row.dataset.sel === id) + (e.key === 'ArrowUp' ? -1 : 1)];
    if (!next) return;
    const held = anchors.get(list);
    if (held === undefined || !rows.some((row) => row.dataset.sel === held)) anchors.set(list, id);
    next.focus();
    point(list, view, next.dataset.sel!, { ctrl: false, shift: true });
  }
}

/**
 * Ctrl+A highlights every row on screen, Esc drops the highlight; not while typing or in a dialog or menu. Neither
 * changes a tick: a box inside the highlight does.
 */
export function selectionKey(e: KeyboardEvent, list: string) {
  if (e.defaultPrevented || document.querySelector('dialog[open],[role=menu]')) return;
  if ((e.target as Element).matches?.('input:not([type=checkbox]),select,textarea')) return;
  const view = document.getElementById(list);
  if (!view) return;
  if (e.key === 'Escape') {
    anchors.delete(list);
    highlight(list, new Set());
  } else if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'a') {
    e.preventDefault();
    highlight(list, new Set(rowsIn(view)));
  }
}

/** The keys of the list on screen, and the end of the highlight when what it shows changes. */
export function useSelectionKeys({ list }: Picks, view: string) {
  // at commit, not after the paint: the next box click must already find the highlight gone
  useLayoutEffect(() => seeView(list, view), [list, view]);
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => selectionKey(e, list);
    addEventListener('keydown', onKey);
    return () => removeEventListener('keydown', onKey);
  }, [list]);
}
