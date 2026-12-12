// The menu of a chat row (Add-MirrorChatContextMenu), at the pointer. "Reflect to" lists its targets in the menu itself.
import { PointerMenu, type MenuEntry } from '../../../components/Menu';
import { profiles } from '../../../shell/store';
import { archiveFor } from '../actions/CodexArchive';
import { blockOf, startRelocate } from '../actions/Relocate';
import { useFileEntries } from '../actions/files';
import { cliMenu, startRename } from '../actions/renaming';
import { storageEntries } from '../actions/storage';
import { renameBlock } from '../rename';
import { openMirrorFile, reflect, reflectTargets, rowMenu, setCodexSync, targetName, togglePin, type RowMenu as Row } from './store';

const notPinned = 'Pin the chat first';

function entries(m: Row): MenuEntry[] {
  const { pinned, canPin, codexSync, canOpen } = m.state;
  const names = [{ profileId: m.profileId, chatId: m.chatId, title: m.title }];
  const noRename = renameBlock(m.harness, names);
  const list: MenuEntry[] = [
    { label: 'Rename…', disabled: noRename || undefined, onSelect: () => startRename(m.harness, names) },
    'separator',
    // without a transcript there is nothing to say: the entry is only off
    { label: pinned ? 'Unpin' : 'Pin for live mirror', disabled: pinned || canPin ? undefined : 'No transcript was found', onSelect: () => void togglePin(m) },
    'separator',
  ];
  if (pinned) list.push({ head: 'Reflect to' }, ...reflectTargets(m.harness).map((t) => ({ label: targetName(t), onSelect: () => void reflect(m, t) })));
  else list.push({ label: 'Reflect to', disabled: notPinned });
  if (pinned && m.harness === 'claude') {
    const codex = profiles.value.filter((p) => p.harness === 'codex');
    list.push('separator');
    // with more than one Codex profile, turning the sync on asks which
    if (!codexSync && codex.length > 1) list.push({ head: 'Sync to Codex' }, ...codex.map((p) => ({ label: p.name, onSelect: () => void setCodexSync(m, p.id) })));
    else list.push({
      label: 'Sync to Codex',
      checked: codexSync,
      stay: true, // a tick box and not one of a group; this menu closes on any choice
      disabled: codexSync || codex.length ? undefined : 'No Codex profile was found',
      onSelect: () => void setCodexSync(m, codexSync ? null : codex[0].id),
    });
  }
  list.push('separator', { label: 'Open mirror file', disabled: canOpen ? undefined : notPinned, onSelect: () => void openMirrorFile(m) });
  return list;
}

export function RowMenu() {
  const m = rowMenu.value;
  const cli = cliMenu.value;
  const files = useFileEntries(cli ? 'claude' : (m?.harness ?? 'claude'), cli ? cli.target : (m ?? undefined));
  // a command-line chat has no mirror
  if (cli) {
    const entry = { label: 'Rename…', onSelect: () => startRename('claude', [cli.target]) };
    return <PointerMenu x={cli.x} y={cli.y} label={`Chat ${cli.target.title}`} entries={[entry, 'separator', ...files, 'separator', ...storageEntries('claude', [cli.target])]} onClose={() => (cliMenu.value = null)} />;
  }
  if (!m) return null;
  // like Rename, these take the row the menu is on, never the ticks
  const storage = storageEntries(m.harness, [{ profileId: m.profileId, chatId: m.chatId, title: m.title }]);
  // Codex's own Archive only hides the chat; it sits apart from "Archive to storage…" in the block below
  const hide: MenuEntry[] = m.harness === 'codex'
    ? [{ label: 'Archive…', onSelect: () => (archiveFor.value = [{ profileId: m.profileId, chatId: m.chatId, title: m.title }]) }, 'separator']
    : [];
  // UI-47: the row's own folder; a chat whose folder is there is refused with the reason
  const row = [{ profileId: m.profileId, chatId: m.chatId, title: m.title }];
  const folder: MenuEntry[] = [{ label: 'Choose folder…', disabled: blockOf(m.harness, row) || undefined, onSelect: () => void startRelocate(m.harness, row) }, 'separator'];
  return <PointerMenu x={m.x} y={m.y} label={`Chat ${m.title}`} entries={[...entries(m), 'separator', ...files, 'separator', ...folder, ...hide, ...storage]} onClose={() => (rowMenu.value = null)} />;
}
