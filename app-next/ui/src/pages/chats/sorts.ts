// The sort chosen for each kind of chat table, kept in the settings across restarts.
import { signal } from '@preact/signals';
import { call, type ListSort } from '../../bridge';
import { cycle } from './sort';

export type TableKind = keyof ListSort;

export const sorts = signal<Partial<ListSort>>({});
let clicked = false;

// the first table drawn reads them; a click made before the answer wins
let read: Promise<void> | undefined;
export const loadSorts = () =>
  (read ??= call('settings.read').then(
    (view) => {
      if (!clicked) sorts.value = view.sorts;
    },
    () => void (read = undefined),
  ));

export function toggleSort(kind: TableKind, key: string) {
  clicked = true;
  sorts.value = { ...sorts.value, [kind]: cycle(sorts.value[kind], key) ?? null };
  const listSort = { chats: null, from: null, to: null, storage: null, drive: null, ...sorts.value };
  // refused while the old switcher runs: the choice then lasts until this window closes, and its banner says why
  void call('settings.set', { keepInTray: null, startWithWindows: null, listSort, theme: null }).catch(() => {});
}
