// Under the list: what can be done with the ticked chats. Move, Set parent, Merge and Archive only stage; Apply is on the strip.
import { Icon, type IconName } from '../../components/Icon';
import { MenuButton, type MenuEntry } from '../../components/Menu';
import { mergeFor } from '../../dialogs/merge/MergeDialog';
import { openSync } from '../../dialogs/sync/store';
import { harnesses, profiles, type ShellProfile } from '../../shell/store';
import { launch } from '../profile/actions';
import { busy } from './actions/apply';
import { parentFor } from './actions/ParentDialog';
import { stageArchive, stageMove, stageParent, type MergeMode } from './actions/staging';
import { chatsId, update, type ProfileChats } from './store';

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
    // moving across harnesses comes with the transfer: Claude targets only for now
    const list = h.id === 'claude' ? profiles.value.filter((p) => p.harness === h.id && p.key !== profile.key) : [];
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
  const clear = () => update(chatsId(profile), { ticked: new Set() });
  const canMove = claude && n > 0 && !!target && target.harness === 'claude' && !busy();

  // Drive sync takes Claude chats for now; the preview writes nothing
  const drive = !claude ? later : n ? undefined : 'Tick a chat first';
  const sync = (tab: 'pull' | 'push') => openSync({ profileId: profile.id, tab, keys: [...state.ticked].map((id) => `claude:${id}`), ticked: [...state.ticked] });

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
    ...(claude ? [needs('Make top level', 'top', n > 0, topLevel), off('Tick with child sessions', 'ticks'), off('Move whole project…', 'move'), 'separator' as const] : []),
    { label: 'Continue here', icon: 'play', disabled: claude ? undefined : later, onSelect: () => void launch(profile) },
    off('Resume in terminal', 'term'),
    // Antigravity has no fork
    ...(profile.harness === 'agy' ? [] : [off('Fork in terminal', 'fork')]),
    'separator',
    off('Choose folder…', 'folder'),
  ];

  return (
    <div class="bar">
      {n > 0 && <span class="cnt">{n} ticked</span>}
      {!transfer && (
        <span class="split">
          <button type="button" class="btn" aria-disabled={!canMove} title={canMove ? 'Stage a copy; Apply writes it' : claude ? 'Tick a chat first' : later} onClick={move}>
            <Icon name="arrowRight" />
            Move {n > 0 && `${n} `}to <b>{claude && target ? `${harness} · ${target.name}` : '…'}</b>
          </button>
          <MenuButton label="Choose target" class="btn dd" up left entries={targetEntries(profile, target)}>
            <Icon name="chevD" />
          </MenuButton>
        </span>
      )}
      <Act label="Push" icon="push" why={drive} onClick={() => sync('push')} />
      <Act label="Pull" icon="pull" why={drive} onClick={() => sync('pull')} />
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
