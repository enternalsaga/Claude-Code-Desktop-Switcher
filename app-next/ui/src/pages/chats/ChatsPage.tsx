// The chats page of a profile (scenes sc01-sc05, sc18-sc26, P27, P28).
import { useEffect } from 'preact/hooks';
import { dragHint } from '../../components/treeDrag/treeDrag';
import { tickedText } from '../../components/selection';
import { MergeDialog } from '../../dialogs/merge/MergeDialog';
import { loadedAt, loading, profiles, selected, type ShellProfile } from '../../shell/store';
import { refreshDrive } from '../drive/store';
import { ParentDialog } from './actions/ParentDialog';
import { PreviewDialog } from './actions/PreviewDialog';
import { movable } from './actions/targets';
import { shown } from './actions/staging';
import { Strip } from './actions/Strip';
import { ChatList } from './ChatList';
import { CommandBar, targetOf } from './CommandBar';
import { marksOf } from './driveStatus';
import { ProfileHeader } from '../profile/ProfileHeader';
import { AgyQuota } from './harness/AgyQuota';
import { chatsId, openChats, stateOf, transferView, type ProfileChats } from './store';
import { Transfer } from './transfer/Transfer';
import { Toolbar } from './Toolbar';
import { viewOf, type View } from './view';
import './chats.css';

function status(state: ProfileChats, view: View | undefined) {
  if (!view) return '';
  const q = state.search.trim();
  const n = state.ticked.size;
  const ticks = n ? ` · ${tickedText(n, view.hiddenTicks)}` : '';
  if (q) return `${view.shown} match “${q}” · ${view.total} chats${ticks}`;
  const count = view.shown < view.total && state.show !== 'all' ? `${view.shown} of ${view.total}` : view.total;
  return `${count} chats${ticks}`;
}

const toCount = (profile: ShellProfile, state: ProfileChats) => {
  const target = targetOf(profile, state.target);
  const total = stateOf(target ? chatsId(target) : '').data?.chats.length;
  return total === undefined ? '' : ` · To ${total} chats`;
};

// alone reads the drag, so that the page is not drawn again while the pointer moves
const StatusText = ({ text }: { text: string }) => <span class="sst">{dragHint.value || text}</span>;

export function ChatsPage() {
  const profile = profiles.value.find((x) => x.key === selected.value) ?? profiles.value[0];
  // a refresh of the shell (F5, the button) reads the chats again too
  const at = loadedAt.value;
  useEffect(() => {
    if (profile) void openChats(chatsId(profile));
  }, [profile?.key, at]);
  // Drive is read when the page opens and on a refresh, never while the list is drawn; nothing happens until sync is set up
  useEffect(() => void refreshDrive(), [at]);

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
  const id = chatsId(profile);
  const read = stateOf(id);
  // the list, the command bar and the dialogs all work on the tree as it is drawn
  const state = read.data ? { ...read, data: shown(id, read.data) } : read;
  const view = state.data && viewOf(state.data, state.projects, state.search, state.ticked, state.show, marksOf(id));
  const claude = profile.harness === 'claude';
  const moves = movable(profile.harness);
  const transfer = moves && transferView.value;
  return (
    <>
      <ProfileHeader profile={profile} />
      {profile.harness === 'agy' && profile.can?.rename && <AgyQuota profile={profile} />}
      <Toolbar profileId={id} state={state} claude={claude} moves={moves} />
      <Strip />
      {transfer ? <Transfer profile={profile} state={state} view={view} /> : <ChatList profileId={id} name={profile.name} state={state} view={view} />}
      <CommandBar profile={profile} state={state} transfer={transfer} hidden={view?.hiddenTicks ?? 0} />
      <div class="ss" role="status">
        <StatusText text={transfer ? `From ${status(state, view)}${toCount(profile, state)}` : status(state, view)} />
      </div>
      <PreviewDialog />
      <ParentDialog />
      <MergeDialog />
    </>
  );
}
