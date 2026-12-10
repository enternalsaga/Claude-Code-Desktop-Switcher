// Under the list: what can be done with the ticked chats. Move, Set parent, Merge and Archive only stage; Apply is on the strip.
import { Icon, type IconName } from '../../components/Icon';
import { MenuButton, type MenuEntry } from '../../components/Menu';
import { mergeFor } from '../../dialogs/merge/MergeDialog';
import { harnesses, profiles, type ShellProfile } from '../../shell/store';
import { launch } from '../profile/actions';
import { busy } from './actions/apply';
import { parentFor } from './actions/ParentDialog';
import { stageArchive, stageMove, stageParent, type MergeMode } from './actions/staging';
import { update, type ProfileChats } from './store';

const later = 'Available in a later version';

/** The profile after this one, of the same harness: where Move to points until another is chosen (R1). */
export function targetOf(profile: ShellProfile, chosen: string | undefined): ShellProfile | undefined {
  const same = profiles.value.filter((p) => p.harness === profile.harness);
  const picked = same.find((p) => p.id === chosen && p.id !== profile.id);
  const next = same[(same.findIndex((p) => p.id === profile.id) + 1) % same.length];
  return picked ?? (next?.id === profile.id ? undefined : next);
}

// grouped by harness, the current one first
export function targetEntries(profile: ShellProfile, target: ShellProfile | undefined): MenuEntry[] {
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

// what needs a ticked chat says so
const needs = (label: string, icon: IconName, on: boolean, onSelect: () => void): MenuEntry =>
  ({ label, icon, disabled: on ? undefined : 'Tick a chat first', onSelect });

function Off({ label, icon, text = label }: { label: string; icon: IconName; text?: string }) {
  return (
    <button type="button" class="btn" aria-disabled="true" title={`${label}: ${later}`}>
      <Icon name={icon} />
      {text}
    </button>
  );
}

function Act({ label, icon, why, onClick }: { label: string; icon: IconName; why?: string; onClick: () => void }) {
  return (
    <button type="button" class="btn" aria-disabled={!!why} title={why} onClick={() => !why && onClick()}>
      <Icon name={icon} />
      {label}
    </button>
  );
}

export function CommandBar({ profile, state, transfer }: { profile: ShellProfile; state: ProfileChats; transfer: boolean }) {
  const n = state.ticked.size;
  const target = targetOf(profile, state.target);
  const harness = harnesses.find((h) => h.id === profile.harness)!.label;
  const claude = profile.harness === 'claude';
  const rows = (state.data?.chats ?? []).filter((c) => state.ticked.has(c.id));
  const refs = rows.map((c) => ({ id: c.id, title: c.title }));
  const clear = () => update(profile.id, { ticked: new Set() });
  const canMove = claude && n > 0 && !!target && target.harness === 'claude' && !busy();

  const move = () => {
    if (!canMove) return;
    stageMove(profile.id, target.id, refs);
    clear();
  };
  const archive = () => {
    stageArchive(profile.id, refs);
    clear();
  };
  const openMerge = (mode: MergeMode) => (mergeFor.value = { profileId: profile.id, mode, chats: rows, data: state.data! });
  const merges: MenuEntry[] = [
    { label: 'Into the newer', icon: 'merge', onSelect: () => openMerge('newer') },
    { label: 'Content…', icon: 'layers', onSelect: () => openMerge('append') },
  ];
  const topLevel = () => {
    stageParent(profile.id, refs, null);
    clear();
  };
  const more: MenuEntry[] = [
    needs('Make top level', 'top', claude && n > 0, topLevel),
    off('Tick with child sessions', 'ticks'),
    off('Move whole project…', 'move'),
    'separator',
    { label: 'Continue here', icon: 'play', disabled: claude ? undefined : later, onSelect: () => void launch(profile) },
    off('Resume in terminal', 'term'),
    off('Fork in terminal', 'fork'),
    'separator',
    off('Choose folder…', 'folder'),
  ];

  return (
    <div class="bar">
      {n > 0 && <span class="cnt">{n} ticked</span>}
      {!transfer && (
        <span class="split">
          <button type="button" class="btn" aria-disabled={!canMove} title={canMove ? 'Stage a copy; Apply writes it' : 'Tick a chat first'} onClick={move}>
            <Icon name="arrowRight" />
            Move {n > 0 && `${n} `}to <b>{target ? `${harness} · ${target.name}` : '…'}</b>
          </button>
          <MenuButton label="Choose target" class="btn dd" up left entries={targetEntries(profile, target)}>
            <Icon name="chevD" />
          </MenuButton>
        </span>
      )}
      <Off label="Push to Drive" text="Push" icon="push" />
      <Off label="Pull from Drive" text="Pull" icon="pull" />
      {n > 0 && claude && (
        <>
          <span class="sep" />
          <Act label="Archive…" icon="archive" onClick={archive} />
          <Act label="Set parent…" icon="tree" onClick={() => (parentFor.value = { profileId: profile.id, chats: refs, data: state.data! })} />
          {n < 2 ? (
            <Act label="Merge" icon="merge" why="Tick two chats or more" onClick={() => {}} />
          ) : (
            <MenuButton label="Merge" class="btn" up entries={merges}>
              <Icon name="merge" />
              Merge
              <Icon name="chevD" />
            </MenuButton>
          )}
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
