// The menu of a chat row (Add-MirrorChatContextMenu), at the pointer. "Reflect to" lists its targets in the menu itself.
import { PointerMenu, type MenuEntry } from '../../../components/Menu';
import { profiles } from '../../../shell/store';
import { openMirrorFile, reflect, reflectTargets, rowMenu, setCodexSync, targetName, togglePin, type RowMenu as Row } from './store';

const notPinned = 'Pin the chat first';

function entries(m: Row): MenuEntry[] {
  const { pinned, canPin, codexSync, canOpen } = m.state;
  const list: MenuEntry[] = [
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
  if (!m) return null;
  return <PointerMenu x={m.x} y={m.y} label={`Mirror of ${m.title}`} entries={entries(m)} onClose={() => (rowMenu.value = null)} />;
}
