// Under the list: what can be done with the ticked chats. Everything that writes waits for the lanes that write.
import { Icon, type IconName } from '../../components/Icon';
import { MenuButton, type MenuEntry } from '../../components/Menu';
import { harnesses, profiles, type ShellProfile } from '../../shell/store';
import { update, type ProfileChats } from './store';

const later = 'Available in a later version';

/** The profile after this one, of the same harness: where Move to points until another is chosen (R1). */
function targetOf(profile: ShellProfile, chosen: string | undefined): ShellProfile | undefined {
  const same = profiles.value.filter((p) => p.harness === profile.harness);
  const picked = same.find((p) => p.id === chosen && p.id !== profile.id);
  const next = same[(same.findIndex((p) => p.id === profile.id) + 1) % same.length];
  return picked ?? (next?.id === profile.id ? undefined : next);
}

// grouped by harness, the current one first
function targetEntries(profile: ShellProfile, target: ShellProfile | undefined): MenuEntry[] {
  const order = [...harnesses].sort((a, b) => Number(b.id === profile.harness) - Number(a.id === profile.harness));
  return order.flatMap((h, i) => {
    const list = profiles.value.filter((p) => p.harness === h.id && p.key !== profile.key);
    if (!list.length) return [];
    const items = list.map((p) => ({
      label: p.name,
      dot: p.running,
      keys: p.running ? 'running' : undefined,
      checked: p.key === target?.key,
      onSelect: () => update(profile.id, { target: p.id }),
    }));
    return [...(i ? ['separator' as const] : []), { head: h.label }, ...items];
  });
}

const off = (label: string, icon: IconName): MenuEntry => ({ label, icon, disabled: later });

const more: MenuEntry[] = [
  off('Make top level', 'top'),
  off('Tick with child sessions', 'ticks'),
  off('Move whole project…', 'move'),
  'separator',
  off('Continue here', 'play'),
  off('Resume in terminal', 'term'),
  off('Fork in terminal', 'fork'),
  'separator',
  off('Choose folder…', 'folder'),
];

function Off({ label, icon, text = label }: { label: string; icon: IconName; text?: string }) {
  return (
    <button type="button" class="btn" aria-disabled="true" title={`${label}: ${later}`}>
      <Icon name={icon} />
      {text}
    </button>
  );
}

export function CommandBar({ profile, state }: { profile: ShellProfile; state: ProfileChats }) {
  const n = state.ticked.size;
  const target = targetOf(profile, state.target);
  const harness = harnesses.find((h) => h.id === profile.harness)!.label;
  return (
    <div class="bar">
      {n > 0 && <span class="cnt">{n} ticked</span>}
      <span class="split">
        <button type="button" class="btn" aria-disabled="true" title={later}>
          <Icon name="arrowRight" />
          Move {n > 0 && `${n} `}to <b>{target ? `${harness} · ${target.name}` : '…'}</b>
        </button>
        <MenuButton label="Choose target" class="btn dd" up left entries={targetEntries(profile, target)}>
          <Icon name="chevD" />
        </MenuButton>
      </span>
      <Off label="Push to Drive" text="Push" icon="push" />
      <Off label="Pull from Drive" text="Pull" icon="pull" />
      {n > 0 && (
        <>
          <span class="sep" />
          <Off label="Archive…" icon="archive" />
          <Off label="Set parent…" icon="tree" />
          <Off label="Merge" icon="merge" />
        </>
      )}
      <span class="ml">
        <MenuButton label="More chat actions" up entries={more}>
          <Icon name="dots" />
        </MenuButton>
      </span>
    </div>
  );
}
