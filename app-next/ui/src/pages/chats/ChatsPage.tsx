// The chats page of a profile (scenes sc01-sc03, sc05, P27, P28), read only.
import { useEffect } from 'preact/hooks';
import { Icon } from '../../components/Icon';
import { MenuButton, type MenuEntry } from '../../components/Menu';
import { openMissing } from '../../dialogs/missing/store';
import { harnesses, loadedAt, loading, profiles, selected, type ShellProfile } from '../../shell/store';
import { ChatList } from './ChatList';
import { CommandBar } from './CommandBar';
import { openChats, stateOf, type ProfileChats } from './store';
import { Toolbar } from './Toolbar';
import { viewOf, type View } from './view';
import './chats.css';

const later = 'Available in a later version';

const profileMenu = (p: ShellProfile): MenuEntry[] => {
  const claude = p.harness === 'claude';
  return [
    { label: 'Add account', icon: 'plus', keys: 'Ctrl+N', disabled: later },
    ...(claude ? [{ label: 'Rename…', icon: 'pencil', keys: 'F2', disabled: later } as const] : []),
    { label: 'Add shortcuts', icon: 'shortcut', disabled: later },
    ...(claude ? [{ label: 'Open folder', icon: 'folder', disabled: later } as const] : []),
    'separator',
    { label: 'Why is a chat missing?', icon: 'search', disabled: claude ? undefined : later, onSelect: () => openMissing(p) },
    { label: 'Stop stuck processes', icon: 'stop', disabled: later },
    ...(claude ? ['separator' as const, { label: 'Delete…', icon: 'trash', keys: 'Del', disabled: later } as const] : []),
  ];
};

function Header({ profile }: { profile: ShellProfile }) {
  const label = harnesses.find((h) => h.id === profile.harness)!.label;
  const meta = [label, profile.running ? 'running' : 'idle', profile.isOriginal && 'your original'].filter(Boolean).join(' · ');
  return (
    <div class="ph">
      <div class="tl">
        <h1>{profile.name}</h1>
        <div class="meta">{meta}</div>
      </div>
      <button type="button" class="btn" aria-disabled="true" title={later}>
        <Icon name={profile.running ? 'swap' : 'play'} />
        {profile.running ? 'Switch to' : 'Launch'}
      </button>
      <MenuButton key={profile.key} label="Profile actions" entries={profileMenu(profile)}>
        <Icon name="dots" />
      </MenuButton>
    </div>
  );
}

function status(state: ProfileChats, view: View | undefined) {
  if (!view) return '';
  const q = state.search.trim();
  if (q) return `${view.shown} match “${q}” · ${view.total} chats`;
  const n = state.ticked.size;
  const hidden = view.hiddenTicks ? ` (${view.hiddenTicks} hidden by the filter)` : '';
  return `${view.total} chats${n ? ` · ${n} ticked${hidden}` : ''}`;
}

export function ChatsPage() {
  const profile = profiles.value.find((x) => x.key === selected.value) ?? profiles.value[0];
  // a refresh of the shell (F5, the button) reads the chats again too
  const at = loadedAt.value;
  useEffect(() => {
    if (profile) void openChats(profile.id);
  }, [profile?.id, at]);

  if (!profile) {
    return (
      <>
        <div class="ph">
          <h1>Profiles</h1>
        </div>
        <div class="lv" id="chats">
          <div class="emp">{loading.value ? 'Reading profiles…' : 'No profile found.'}</div>
        </div>
      </>
    );
  }
  const state = stateOf(profile.id);
  const view = state.data && viewOf(state.data, state.projects, state.search, state.ticked);
  return (
    <>
      <Header profile={profile} />
      <Toolbar profileId={profile.id} state={state} />
      <ChatList profileId={profile.id} name={profile.name} state={state} view={view} />
      <CommandBar profile={profile} state={state} />
      <div class="ss" role="status">
        <span class="sst">{status(state, view)}</span>
      </div>
    </>
  );
}
