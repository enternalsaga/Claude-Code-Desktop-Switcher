// The menu of a chat row (Add-MirrorChatContextMenu), at the pointer. "Reflect to" lists its targets in the menu itself.
import { useEffect, useRef } from 'preact/hooks';
import { Icon } from '../../../components/Icon';
import type { MenuEntry } from '../../../components/Menu';
import { profiles } from '../../../shell/store';
import './mirror.css';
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
      disabled: codexSync || codex.length ? undefined : 'No Codex profile was found',
      onSelect: () => void setCodexSync(m, codexSync ? null : codex[0].id),
    });
  }
  list.push('separator', { label: 'Open mirror file', disabled: canOpen ? undefined : notPinned, onSelect: () => void openMirrorFile(m) });
  return list;
}

export function RowMenu() {
  const m = rowMenu.value;
  const box = useRef<HTMLDivElement>(null);
  const items = () => [...box.current!.querySelectorAll<HTMLButtonElement>('[role^="menuitem"]')];
  const close = () => (rowMenu.value = null);

  useEffect(() => {
    if (!m) return;
    const from = document.activeElement as HTMLElement | null;
    // kept inside the window
    const el = box.current!;
    el.style.left = `${Math.max(4, Math.min(m.x, innerWidth - el.offsetWidth - 4))}px`;
    el.style.top = `${Math.max(4, Math.min(m.y, innerHeight - el.offsetHeight - 4))}px`;
    items()[0]?.focus();
    const outside = (e: PointerEvent) => !el.contains(e.target as Node) && close();
    addEventListener('pointerdown', outside);
    return () => {
      removeEventListener('pointerdown', outside);
      from?.focus();
    };
  }, [m]);

  if (!m) return null;
  const onKeyDown = (e: KeyboardEvent) => {
    const all = items();
    const at = all.indexOf(document.activeElement as HTMLButtonElement);
    const to = { ArrowDown: at + 1, ArrowUp: at - 1, Home: 0, End: all.length - 1 }[e.key];
    if (to !== undefined) all[(to + all.length) % all.length]?.focus();
    else if (e.key === 'Escape' || e.key === 'Tab') close();
    else return;
    e.preventDefault();
    e.stopPropagation();
  };

  return (
    <div class="menu rowmenu" role="menu" aria-label={`Mirror of ${m.title}`} ref={box} onKeyDown={onKeyDown}>
      {entries(m).map((entry) => {
        if (entry === 'separator') return <div class="ms" role="separator" />;
        if ('head' in entry) return <div class="mh">{entry.head}</div>;
        return (
          <button
            type="button"
            class="mi np"
            role={entry.checked === undefined ? 'menuitem' : 'menuitemcheckbox'}
            aria-checked={entry.checked}
            aria-disabled={entry.disabled ? true : undefined}
            title={entry.disabled}
            tabIndex={-1}
            onClick={() => {
              if (entry.disabled) return;
              close();
              entry.onSelect?.();
            }}
          >
            <span>{entry.checked && <Icon name="check" />}</span>
            <span class="ml-text">{entry.label}</span>
            <span class="k" />
          </button>
        );
      })}
    </div>
  );
}
