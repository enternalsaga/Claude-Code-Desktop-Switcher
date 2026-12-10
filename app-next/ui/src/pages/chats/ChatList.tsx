// The tree of the profile's chats: project groups, chats under the chat that started them, a tick per row.
import type { ChatRow, ChatsListResult } from '../../bridge';
import { Icon } from '../../components/Icon';
import { ListView, Row } from '../../components/ListView';
import { TreeGroup, TreeTitle } from '../../components/Tree';
import { dragChat } from './actions/gestures';
import type { ToPane } from './transfer/toTree';
import { copied, markOf, staged } from './actions/staging';
import { driveWords, marksOf, type Mark } from './driveStatus';
import { RowMenu } from './mirror/RowMenu';
import { mirrorMarks, openRowMenu, useMirrorPins } from './mirror/store';
import { toggle, update, type ProfileChats } from './store';
import type { Group, View } from './view';

const cols = '30px minmax(0,1fr) 84px 150px 190px';
const head = ['', 'Title', 'Last active', 'Drive', 'Move to'];
// with a pinned chat in the list there is a Mirror column too
const mirrorCols = '30px minmax(0,1fr) 84px 130px 160px 110px';
const mirrorHead = ['', 'Title', 'Last active', 'Drive', 'Mirror', 'Move to'];
// the From pane of the Transfer view
const fromCols = '30px minmax(0,1fr) 78px 96px';
const fromHead = ['', 'Title', 'Last active', 'To'];

function DriveCell({ mark }: { mark?: Mark }) {
  if (!mark) return null;
  const [label, icon] = driveWords[mark.tone];
  return (
    <span class={`ds ${mark.tone}`} title={mark.from ? `${label} · from ${mark.from}` : label}>
      <Icon name={icon} />
      {label}
    </span>
  );
}

function ChatLine({ profileId, chat, ticked, data, to }: { profileId: string; chat: ChatRow; ticked: Set<string>; data: ChatsListResult; to?: ToPane }) {
  const mirror = to ? null : mirrorMarks(profileId, data.chats);
  const live = mirror?.get(chat.id);
  const on = ticked.has(chat.id);
  const mark = markOf(staged.value, copied.value, profileId, chat.id, !!to);
  return (
    <Row
      class={on ? 'tk' : mark.startsWith('✓') ? 'cp' : mark ? 'sg' : undefined}
      data-chat={chat.id}
      onContextMenu={to ? undefined : (e) => void openRowMenu(e, profileId, chat)}
      // dragging stages a Claude move; other harnesses ("codex|work") have none yet
      onMouseDown={profileId.includes('|') ? undefined : (e) => dragChat(e, profileId, chat.id, data, to)}
      cells={[
        <input type="checkbox" class="cx" checked={on} aria-label={`Tick ${chat.title}`} onChange={() => update(profileId, { ticked: toggle(ticked, chat.id) })} />,
        <TreeTitle node={chat}>{chat.title}</TreeTitle>,
        <span class="tm">{chat.when}</span>,
        ...(to ? [] : [<DriveCell mark={marksOf(profileId)?.(chat.id)} />]),
        ...(mirror ? [<span class="mt" title={live}>{live}</span>] : []),
        <span class="mt" title={mark}>{mark}</span>,
      ]}
    />
  );
}

function ProjectGroup({ profileId, group, state, narrowed, to }: { profileId: string; group: Group; state: ProfileChats; narrowed: boolean; to?: ToPane }) {
  const { project, rows } = group;
  // a search opens every group, so that no match stays out of sight
  const open = narrowed || !state.collapsed.has(project.key);
  return (
    <TreeGroup
      name={project.name}
      plain={!project.key}
      count={narrowed ? `${rows.length} of ${project.count}` : project.count}
      note={project.missing ? '(folder not found)' : undefined}
      open={open}
      onToggle={() => update(profileId, { collapsed: toggle(state.collapsed, project.key) })}
    >
      {rows.map((chat) => <ChatLine key={chat.id} profileId={profileId} chat={chat} ticked={state.ticked} data={state.data!} to={to} />)}
    </TreeGroup>
  );
}

export function ChatList({ profileId, name, state, view, to }: { profileId: string; name: string; state: ProfileChats; view?: View; to?: ToPane }) {
  const empty = !view ? 'Reading chats…' : !view.total ? 'This profile has no chats.' : !view.shown ? 'No chat matches.' : '';
  useMirrorPins();
  const mirrored = !to && !!state.data && !!mirrorMarks(profileId, state.data.chats);
  return (
    <>
    <ListView id={to ? 'from' : 'chats'} label={to ? `From ${name}` : `Chats of ${name}`} cols={to ? fromCols : mirrored ? mirrorCols : cols} head={to ? fromHead : mirrored ? mirrorHead : head}>
      {view?.groups.map((group) => <ProjectGroup key={group.project.key} profileId={profileId} group={group} state={state} narrowed={!!state.search.trim() || (state.show !== 'all' && !!marksOf(profileId))} to={to} />)}
      {empty && <div class="emp">{empty}</div>}
    </ListView>
    {!to && <RowMenu />}
    </>
  );
}
