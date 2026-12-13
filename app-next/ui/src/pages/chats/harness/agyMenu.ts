// What the menu of an Antigravity row offers besides Launch (D3). Pure, so "node --test" can run it.
import type { HarnessActions } from '../../../generated/contracts';

export interface AgyEntry {
  id: 'add' | 'rename' | 'shortcuts' | 'quota' | 'delete';
  label: string;
  /** Why it cannot be picked now. */
  disabled?: string;
}

/** Whether Launch / Switch to is offered: not for the agy CLI, which runs in a terminal. */
export const canLaunch = (row: { can?: HarnessActions | null }) => row.can?.launch !== false;

// the IDE and the CLI can do none of it; the app of the computer all but Delete
export function agyMenu(row: { can?: HarnessActions | null; running: boolean }): AgyEntry[] {
  const { can } = row;
  if (!can) return [];
  const entries: AgyEntry[] = [];
  if (can.shortcuts) entries.push({ id: 'add', label: 'Add account' });
  if (can.rename) entries.push({ id: 'rename', label: 'Rename…' });
  if (can.shortcuts) entries.push({ id: 'shortcuts', label: 'Add shortcuts' });
  if (can.rename) entries.push({ id: 'quota', label: 'Refresh quota' });
  if (can.remove) entries.push({ id: 'delete', label: 'Delete…', disabled: row.running ? 'Close it first' : undefined });
  return entries;
}
