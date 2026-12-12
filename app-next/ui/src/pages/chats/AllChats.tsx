// The "All" view of a harness (UI-32): every chat of its profiles in one list. Nothing moves on disk; an action takes the
// ticks of one profile and is that profile's own.
import { useEffect } from 'preact/hooks';
import { Icon, type IconName } from '../../components/Icon';
import { MenuButton, type MenuEntry } from '../../components/Menu';
import { tickedText } from '../../components/selection';
import { MergeDialog } from '../../dialogs/merge/MergeDialog';
import { harnesses, loadedAt, profiles } from '../../shell/store';
import { refreshDrive } from '../drive/store';
import { ParentDialog } from './actions/ParentDialog';
import { PreviewDialog } from './actions/PreviewDialog';
import { RenameDialog } from './actions/RenameDialog';
import { exportChats } from './actions/files';
import { blockOf, startRelocate } from './actions/Relocate';
import { startRename } from './actions/renaming';
import { Strip } from './actions/Strip';
import { allId, bySource, chosenSources, oneProfile, profileData, sourcesOf, storageBlock, type Harness, type MergedData, type MergedRow } from './all';
import { storageEntries } from './actions/storage';
import { ActionDialogs } from '../storage/actions/Actions';
import { ChatList } from './ChatList';
import { CommandBar } from './CommandBar';
import { marksFor } from './driveStatus';
import { renameBlock, type RenameTarget } from './rename';
import { status, StatusText } from './status';
import { chatsId, openChats, stateOf, update, type ProfileChats } from './store';
import { Toolbar } from './Toolbar';
import { viewOf, type View } from './view';
import './chats.css';

/** The harness of an "All" entry of the sidebar ("codex|*"). */
export const allOf = (selected: string) => (selected.endsWith('|*') ? (selected.slice(0, -2) as Harness) : undefined);

const needsOne: [label: string, icon: IconName, claude: boolean][] = [
  ['Move to…', 'arrowRight', false], ['Push', 'push', false], ['Pull', 'pull', false],
  ['Archive…', 'archive', true], ['Set parent…', 'tree', true], ['Merge', 'merge', true],
];

// no profile to act for: every action says why, none is split
function Blocked({ why, harness, targets, hidden, noStorage }: { why: string; harness: Harness; targets: RenameTarget[]; hidden: number; noStorage?: string }) {
  const claude = harness === 'claude';
  const noRename = renameBlock(harness, targets);
  // command-line chats have no profile, and can still be renamed
  const more: MenuEntry[] = [
    { label: 'Rename…', icon: 'pencil', disabled: noRename || undefined, onSelect: () => startRename(harness, targets) },
    // reading takes no profile, so ticks of several can be exported
    { label: 'Export Markdown…', icon: 'lines', disabled: targets.length ? undefined : 'Tick a chat first', onSelect: () => void exportChats(harness, targets) },
    { label: 'Relocate…', icon: 'folder', disabled: blockOf(harness, targets) || undefined, onSelect: () => void startRelocate(harness, targets) },
    'separator',
    // Storage acts on command-line chats too, which have no profile
    ...storageEntries(harness, targets, noStorage),
  ];
  return (
    <div class="bar">
      {targets.length > 0 && <span class="cnt">{tickedText(targets.length, hidden)}</span>}
      {needsOne.filter(([, , only]) => claude || !only).map(([label, icon]) => (
        <button type="button" class="btn" aria-disabled="true" title={why}>
          <Icon name={icon} />
          {label}
        </button>
      ))}
      <span class="ml">
        <MenuButton label="More chat actions" up entries={more}>
          <Icon name="dots" />
        </MenuButton>
      </span>
    </div>
  );
}

function Actions({ harness, state, view }: { harness: Harness; state: ProfileChats; view?: View }) {
  const data = state.data as MergedData | undefined;
  const one = data ? oneProfile(data.chats, state.ticked) : { why: 'Reading chats…', profileId: undefined };
  const profile = profiles.value.find((p) => p.harness === harness && p.id === one.profileId);
  const hidden = view?.hiddenTicks ?? 0;
  if (!data || !profile) {
    const targets = (data?.chats ?? []).filter((c) => state.ticked.has(c.id)).map((c) => ({ profileId: c.profileId, chatId: c.chatId, title: c.title }));
    const noStorage = data ? storageBlock(data.chats, state.ticked) : undefined;
    return <Blocked why={one.why ?? 'Tick chats of one profile'} harness={harness} targets={targets} hidden={hidden} noStorage={noStorage} />;
  }
  const ticked = new Set(data.chats.filter((c) => state.ticked.has(c.id)).map((c) => c.chatId));
  // the profile's own state (its Move-to target), over its part of this list
  const own = { ...stateOf(chatsId(profile)), data: profileData(data, profile.id), ticked };
  return <CommandBar profile={profile} state={own} transfer={false} hidden={hidden} untick={() => update(allId(harness), { ticked: new Set() })} />;
}

export function AllChats({ harness }: { harness: Harness }) {
  const id = allId(harness);
  const label = harnesses.find((h) => h.id === harness)!.label;
  const at = loadedAt.value;
  // the shell's profiles arrive after the window: the actions and the sizes need them
  useEffect(() => void openChats(id), [id, at]);
  useEffect(() => void refreshDrive(), [at]);

  const state = stateOf(id);
  const data = state.data as MergedData | undefined;
  const rows: MergedRow[] = data?.chats ?? [];
  const chosen = chosenSources(state.sources, rows);
  const view = data && viewOf(data, state.projects, state.search, state.ticked, state.show, marksFor(id, rows), (c) => bySource(chosen)(c as MergedRow));
  const count = profiles.value.filter((p) => p.harness === harness).length;
  const unread = data?.unread.length ? ` · not read: ${data.unread.join(', ')}` : '';
  return (
    <>
      <div class="ph">
        <div class="tl">
          <h1>All {label} chats</h1>
          <div class="meta">{`${count} profile${count === 1 ? '' : 's'}${unread}`}</div>
        </div>
      </div>
      <Toolbar profileId={id} state={state} claude={harness === 'claude'} moves={false} noMove="Pick one profile to transfer" sources={{ all: sourcesOf(rows), chosen }} />
      <Strip />
      <ChatList profileId={id} name={`all ${label} profiles`} state={state} view={view} />
      <Actions harness={harness} state={state} view={view} />
      <div class="ss" role="status">
        <StatusText text={status(state, view)} />
      </div>
      <PreviewDialog />
      <ParentDialog />
      <MergeDialog />
      <RenameDialog />
      <ActionDialogs />
    </>
  );
}
