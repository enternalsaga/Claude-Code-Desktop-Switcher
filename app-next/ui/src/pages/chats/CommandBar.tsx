// Under the list: what can be done with the ticked chats. Move, Set parent, Merge and Archive only stage; Apply is on the strip.
import { Icon, type IconName } from '../../components/Icon';
import { MenuButton, type MenuEntry } from '../../components/Menu';
import { tickedText } from '../../components/selection';
import { mergeFor } from '../../dialogs/merge/MergeDialog';
import { openSync } from '../../dialogs/sync/store';
import { harnesses, profiles, type ShellProfile } from '../../shell/store';
import { launch } from '../profile/actions';
import { busy, repairHidden } from './actions/apply';
import { archiveFor } from './actions/CodexArchive';
import { blockOf, startRelocate } from './actions/Relocate';
import { exportChats } from './actions/files';
import { parentFor } from './actions/ParentDialog';
import { startRename } from './actions/renaming';
import { storageEntries } from './actions/storage';
import { copied, markOf, stageArchive, stageParent, stageTo, staged, type MergeMode } from './actions/staging';
import { hintOf, movable, profileName, whyNot } from './actions/targets';
import type { Harness } from './all';
import { renameBlock } from './rename';
import type { ChatRow } from '../../bridge';
import { newerOf } from './transfer/compare';
import { chatsId, stateOf, update, type ProfileChats } from './store';

const later = 'Available in a later version';

/** Until another is chosen, the profile after this one of the same harness (R1), else the first of another. */
export function targetOf(profile: ShellProfile, chosen: string | undefined): ShellProfile | undefined {
  const same = profiles.value.filter((p) => p.harness === profile.harness);
  const picked = profiles.value.find((p) => p.key === chosen && p.key !== profile.key);
  const next = same[(same.findIndex((p) => p.key === profile.key) + 1) % same.length];
  return picked ?? (next && next.key !== profile.key ? next : profiles.value.find((p) => p.harness !== profile.harness));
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
      onSelect: () => update(chatsId(profile), { target: p.key }),
    }));
    return [...(i ? ['separator' as const] : []), { head: h.label }, ...items];
  });
}

const off = (label: string, icon: IconName): MenuEntry => ({ label, icon, disabled: later });

// what needs a ticked chat says so
const needs = (label: string, icon: IconName, on: boolean, onSelect: () => void): MenuEntry =>
  ({ label, icon, disabled: on ? undefined : 'Tick a chat first', onSelect });

function Act({ label, icon, why, tip, onClick }: { label: string; icon: IconName; why?: string; tip?: string; onClick: () => void }) {
  return (
    <button type="button" class="btn" aria-disabled={!!why} title={why ?? tip} onClick={() => !why && onClick()}>
      <Icon name={icon} />
      {label}
    </button>
  );
}

/** UI-60: the ticks "Tick newer" would add, or why it cannot (the same test as ChatList's twin: Claude to Claude only). */
function newerTicks(profile: ShellProfile, target: ShellProfile, state: ProfileChats, shown: ChatRow[]): { add: string[]; why?: string } {
  const there = stateOf(chatsId(target)).data;
  if (!there) return { add: [], why: `Reading ${target.name}…` };
  // a row with any mark (a staged move, merge, archive, a copy just made) does not read "▲ newer here"
  const marked = new Set(shown.filter((c) => markOf(staged.value, copied.value, chatsId(profile), c.id, true)).map((c) => c.id));
  const newer = newerOf(shown, there.chats, marked);
  const add = newer.filter((id) => !state.ticked.has(id));
  return { add, why: !newer.length ? `No chat here is newer than in ${target.name}` : !add.length ? 'Every newer chat is ticked' : undefined };
}

export function CommandBar({ profile, state, transfer, hidden, untick, shown = [] }: { profile: ShellProfile; state: ProfileChats; transfer: boolean; hidden: number; untick?: () => void; shown?: ChatRow[] }) {
  const n = state.ticked.size;
  const target = targetOf(profile, state.target);
  const claude = profile.harness === 'claude';
  const rows = (state.data?.chats ?? []).filter((c) => state.ticked.has(c.id));
  const refs = rows.map((c) => ({ id: c.id, title: c.title }));
  // the merged list keeps its ticks apart from the profile's own page
  const clear = untick ?? (() => update(chatsId(profile), { ticked: new Set() }));
  const from = movable(profile.harness);
  const why = !from ? later : !n ? 'Tick a chat first' : target ? whyNot(profile, target, n) : 'Add another profile first';
  const canMove = !why && !busy();
  // only in the Transfer view, Claude to Claude: another app has other ids and no compare (UI-58)
  const tickNewer = transfer && target && !`${chatsId(profile)}${chatsId(target)}`.includes('|') ? newerTicks(profile, target, state, shown) : undefined;

  // Drive sync takes Claude chats for now; the preview writes nothing
  const drive = !claude ? later : n ? undefined : 'Tick a chat first';
  const sync = (tab: 'pull' | 'push') => openSync({ profileId: profile.id, tab, keys: [...state.ticked].map((id) => `claude:${id}`), ticked: [...state.ticked] });

  const move = () => {
    if (!canMove) return;
    const skipped = stageTo(chatsId(profile), target!, refs);
    if (skipped.length) update(chatsId(profile), { ticked: new Set(skipped) });
    else clear();
  };
  const archive = () => {
    stageArchive(profile.id, refs);
    clear();
  };
  const names = rows.map((c) => ({ profileId: profile.id, chatId: c.id, title: c.title }));
  const noRename = renameBlock(profile.harness as Harness, names);
  const noFolder = blockOf(profile.harness as Harness, names);
  const openMerge = (mode: MergeMode) => (mergeFor.value = { profileId: profile.id, mode, chats: rows, data: state.data!, untick });
  const merges: MenuEntry[] = [
    { label: 'Into the newer', icon: 'merge', onSelect: () => openMerge('newer') },
    { label: 'Content…', icon: 'layers', onSelect: () => openMerge('append') },
  ];
  const topLevel = () => {
    stageParent(profile.id, refs, null);
    clear();
  };
  const more: MenuEntry[] = [
    { label: 'Rename…', icon: 'pencil', disabled: noRename || undefined, onSelect: () => startRename(profile.harness as Harness, names) },
    needs('Export Markdown…', 'lines', n > 0, () => void exportChats(profile.harness as Harness, names)),
    'separator',
    ...(claude ? [needs('Make top level', 'top', n > 0, topLevel), off('Tick with child sessions', 'ticks'), off('Move whole project…', 'move'),
      { label: 'Repair hidden chats…', icon: 'tree' as const, onSelect: () => void repairHidden(profile.id) }, 'separator' as const] : []),
    { label: 'Continue here', icon: 'play', disabled: claude ? undefined : later, onSelect: () => void launch(profile) },
    off('Resume in terminal', 'term'),
    // Antigravity has no fork
    ...(profile.harness === 'agy' ? [] : [off('Fork in terminal', 'fork')]),
    'separator',
    { label: 'Relocate…', icon: 'folder', disabled: noFolder || undefined, onSelect: () => void startRelocate(profile.harness as Harness, names) },
    'separator',
    ...(profile.harness === 'codex' ? [needs('Archive…', 'archive', n > 0, () => (archiveFor.value = names)), 'separator' as const] : []),
    ...storageEntries(profile.harness as Harness, names),
  ];

  return (
    <div class="bar">
      {tickNewer && (
        <Act
          label="Tick newer"
          icon="ticks"
          why={tickNewer.why}
          tip={tickNewer.why ?? `Tick the ${tickNewer.add.length} chats that are newer here than in ${target!.name}`}
          onClick={() => update(chatsId(profile), { ticked: new Set([...state.ticked, ...tickNewer.add]) })}
        />
      )}
      {n > 0 && <span class="cnt">{tickedText(n, hidden)}</span>}
      {!transfer && (
        <span class="split">
          <button type="button" class="btn" aria-disabled={!canMove} title={why ?? `Stage it; Apply writes it. ${hintOf(profile, target!)}`} onClick={move}>
            <Icon name="arrowRight" />
            Move {n > 0 && `${n} `}to <b>{from && target ? profileName(target.key) : '…'}</b>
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
          <Act label="Set parent…" icon="tree" onClick={() => (parentFor.value = { profileId: profile.id, chats: refs, data: state.data!, untick })} />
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
