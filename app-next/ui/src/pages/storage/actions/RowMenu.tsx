// The row menu and the More button of the Storage page: Unarchive, for chats Codex has archived (UI-42B).
import { signal } from '@preact/signals';
import type { StorageRow } from '../../../bridge';
import { Icon } from '../../../components/Icon';
import { MenuButton, PointerMenu, type MenuEntry } from '../../../components/Menu';
import { unarchive } from './store';

export const storageMenu = signal<{ x: number; y: number; row: StorageRow } | null>(null);

const notArchived = 'Only chats Codex has archived';

const entry = (rows: StorageRow[], why: string): MenuEntry => ({
  label: 'Unarchive',
  disabled: rows.length && rows.every((r) => r.archived) ? undefined : why,
  onSelect: () => void unarchive(rows.map((r) => r.key)),
});

export function StorageRowMenu() {
  const m = storageMenu.value;
  if (!m) return null;
  return <PointerMenu x={m.x} y={m.y} label={`Session ${m.row.title}`} entries={[entry([m.row], notArchived)]} onClose={() => (storageMenu.value = null)} />;
}

export function StorageMore({ ticked }: { ticked: StorageRow[] }) {
  return (
    <MenuButton label="More session actions" up entries={[entry(ticked, ticked.length ? notArchived : 'Tick a session first')]}>
      <Icon name="dots" />
    </MenuButton>
  );
}
