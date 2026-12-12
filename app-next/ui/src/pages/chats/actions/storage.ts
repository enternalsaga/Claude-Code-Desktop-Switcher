// UI-42A: Storage's actions on rows of a chat list, in ⋯ More and in the row's menu. The plan, the confirmation, the guards
// and the results are Storage's own (pages/storage/actions).
import type { IconName } from '../../../components/Icon';
import type { MenuEntry } from '../../../components/Menu';
import { hideNotice, profiles, selected, showNotice, type Harness } from '../../../shell/store';
import { planChats, type LiveAction } from '../../storage/actions/store';
import { planCompactChats } from '../../storage/Compact';
import { allId } from '../all';
import { chatsId, refreshChats } from '../store';

export interface StorageTarget {
  /** "" for a command-line chat. */
  profileId: string;
  chatId: string;
  title: string;
}

// the list the page shows now: it is the one the rows were picked on
function onScreen(harness: Harness) {
  if (selected.value.endsWith('|*')) return allId(harness);
  const profile = profiles.value.find((p) => p.key === selected.value) ?? profiles.value[0];
  return profile && chatsId(profile);
}

const report = (text: string) =>
  text ? showNotice({ id: 'chatstorage', kind: 'warn', text, dismiss: () => hideNotice('chatstorage') }) : hideNotice('chatstorage');

const compact = (harness: Harness, targets: StorageTarget[], compress: boolean) =>
  void planCompactChats(targets.map((t) => ({ harness, ...t })), compress, report);

function run(harness: Harness, action: LiveAction, targets: StorageTarget[]) {
  const list = onScreen(harness);
  const picks = targets.map(({ profileId, chatId, title }) => ({ harness, profileId, chatId, title }));
  void planChats(action, picks, () => list && void refreshChats(list, true), report);
}

/** <paramref name="why"/>: why the picked rows cannot be taken; without it, only an empty pick is refused. */
export function storageEntries(harness: Harness, targets: StorageTarget[], why?: string): MenuEntry[] {
  const disabled = why ?? (targets.length ? undefined : 'Tick a chat first');
  const entry = (action: LiveAction, icon: IconName, label: string): MenuEntry =>
    ({ label, icon, disabled, onSelect: () => run(harness, action, targets) });
  return [
    entry('trim', 'scissors', 'Trim…'),
    entry('clear', 'eraser', 'Clear…'),
    entry('summarize', 'lines', 'Summarize…'),
    // Claude's rows have the list's own Archive, which hides
    ...(harness === 'claude' ? [] : [entry('archive', 'archive', 'Archive to storage…')]),
    { label: 'Compact…', icon: 'layers', disabled, onSelect: () => compact(harness, targets, true) },
    { label: 'Uncompact…', icon: 'layers', disabled, onSelect: () => compact(harness, targets, false) },
    entry('delete', 'trash', 'Delete…'),
  ];
}
