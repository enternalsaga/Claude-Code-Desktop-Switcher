// The chats page of a profile (scenes sc01-sc05, sc20-sc24, P27, P28).
import { useEffect } from 'preact/hooks';
import { MergeDialog } from '../../dialogs/merge/MergeDialog';
import { loadedAt, loading, profiles, selected } from '../../shell/store';
import { listenForDrops } from './actions/dnd';
import { ParentDialog } from './actions/ParentDialog';
import { PreviewDialog } from './actions/PreviewDialog';
import { Strip } from './actions/Strip';
import { ChatList } from './ChatList';
import { CommandBar } from './CommandBar';
import { ProfileHeader } from '../profile/ProfileHeader';
import { openChats, stateOf, type ProfileChats } from './store';
import { Toolbar } from './Toolbar';
import { viewOf, type View } from './view';
import './chats.css';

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
  useEffect(listenForDrops, []);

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
      <ProfileHeader profile={profile} />
      <Toolbar profileId={profile.id} state={state} />
      <Strip />
      <ChatList profileId={profile.id} name={profile.name} state={state} view={view} />
      <CommandBar profile={profile} state={state} />
      <div class="ss" role="status">
        <span class="sst">{status(state, view)}</span>
      </div>
      <PreviewDialog />
      <ParentDialog />
      <MergeDialog />
    </>
  );
}
