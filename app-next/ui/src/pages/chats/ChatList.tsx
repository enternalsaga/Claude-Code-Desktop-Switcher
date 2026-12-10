// The tree of the profile's chats: project groups, chats under the chat that started them, a tick per row.
import type { ChatRow } from '../../bridge';
import { ListView, Row } from '../../components/ListView';
import { TreeGroup, TreeTitle } from '../../components/Tree';
import { startDrag } from './actions/dnd';
import { copied, markOf, staged } from './actions/staging';
import { toggle, update, type ProfileChats } from './store';
import type { Group, View } from './view';

const cols = '30px minmax(0,1fr) 84px 150px 190px';
const head = ['', 'Title', 'Last active', 'Drive', 'Move to'];

function ChatLine({ profileId, chat, ticked }: { profileId: string; chat: ChatRow; ticked: Set<string> }) {
  const on = ticked.has(chat.id);
  const mark = markOf(staged.value, copied.value, profileId, chat.id);
  return (
    <Row
      class={on ? 'tk' : mark.startsWith('✓') ? 'cp' : mark ? 'sg' : undefined}
      draggable
      onDragStart={(e) => startDrag(e, profileId, chat.id)}
      cells={[
        <input type="checkbox" class="cx" checked={on} aria-label={`Tick ${chat.title}`} onChange={() => update(profileId, { ticked: toggle(ticked, chat.id) })} />,
        <TreeTitle node={chat}>{chat.title}</TreeTitle>,
        <span class="tm">{chat.when}</span>,
        // Drive is filled by the lane that brings sync
        '',
        <span class="mt" title={mark}>{mark}</span>,
      ]}
    />
  );
}

function ProjectGroup({ profileId, group, state, narrowed }: { profileId: string; group: Group; state: ProfileChats; narrowed: boolean }) {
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
      {rows.map((chat) => <ChatLine key={chat.id} profileId={profileId} chat={chat} ticked={state.ticked} />)}
    </TreeGroup>
  );
}

export function ChatList({ profileId, name, state, view }: { profileId: string; name: string; state: ProfileChats; view?: View }) {
  const empty = !view ? 'Reading chats…' : !view.total ? 'This profile has no chats.' : !view.shown ? 'No chat matches.' : '';
  return (
    <ListView id="chats" label={`Chats of ${name}`} cols={cols} head={head}>
      {view?.groups.map((group) => <ProjectGroup key={group.project.key} profileId={profileId} group={group} state={state} narrowed={!!state.search.trim()} />)}
      {empty && <div class="emp">{empty}</div>}
    </ListView>
  );
}
