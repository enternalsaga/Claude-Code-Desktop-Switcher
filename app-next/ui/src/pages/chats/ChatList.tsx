// The tree of the profile's chats: project groups, chats under the chat that started them, a tick per row.
import { useEffect } from 'preact/hooks';
import type { ChatRow, ChatsListResult } from '../../bridge';
import { Icon } from '../../components/Icon';
import { ListView, Row } from '../../components/ListView';
import { clickRow, lit, noTextSelect, tickBox, useSelectionKeys, type Picks } from '../../components/selection';
import { TreeGroup, TreeTitle } from '../../components/Tree';
import { dragChat } from './actions/gestures';
import { size } from '../../shell/format';
import type { ToPane } from './transfer/toTree';
import { copied, markOf, staged } from './actions/staging';
import { driveWords, marksOf, type Mark, type Tone } from './driveStatus';
import { RowMenu } from './mirror/RowMenu';
import { mirrorMarks, openRowMenu, useMirrorPins } from './mirror/store';
import { sortGroups, type Values } from './sort';
import { loadSorts, sorts, toggleSort } from './sorts';
import { toggle, update, type ProfileChats } from './store';
import type { Group, View } from './view';

const cols = '30px minmax(0,1fr) 84px 72px 150px 190px';
// over its numbers, which are right-aligned
const sizeHead = <span class="num">Size</span>;
const head = ['', 'Title', 'Last active', sizeHead, 'Drive', 'Move to'];
// with a pinned chat in the list there is a Mirror column too
const mirrorCols = '30px minmax(0,1fr) 84px 72px 130px 160px 110px';
const mirrorHead = ['', 'Title', 'Last active', sizeHead, 'Drive', 'Mirror', 'Move to'];
// the From pane of the Transfer view
const fromCols = '30px minmax(0,1fr) 78px 96px';
const fromHead = ['', 'Title', 'Last active', 'To'];

// Drive order: what needs action comes first when descending
const driveRank: Record<Tone, number> = { off: 0, ok: 1, push: 2, pull: 3, both: 4 };

const picksOf = (profileId: string, ticked: Set<string>, to?: ToPane): Picks => ({
  list: to ? 'from' : 'chats',
  set: ticked,
  save: (next) => update(profileId, { ticked: next }),
});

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

function ChatLine({ profileId, chat, ticked, data, bytes, to }: { profileId: string; chat: ChatRow; ticked: Set<string>; data: ChatsListResult; bytes?: number; to?: ToPane }) {
  const mirror = to ? null : mirrorMarks(profileId, data.chats);
  const live = mirror?.get(chat.id);
  const on = ticked.has(chat.id);
  const mark = markOf(staged.value, copied.value, profileId, chat.id, !!to);
  return (
    <Row
      class={`${mark.startsWith('✓') ? 'cp' : mark ? 'sg' : ''}${lit(to ? 'from' : 'chats', chat.id) ? ' hl' : ''}`}
      data-chat={chat.id}
      data-sel={chat.id}
      onClick={(e) => clickRow(e, chat.id, to ? 'from' : 'chats')}
      onContextMenu={to ? undefined : (e) => void openRowMenu(e, profileId, chat)}
      // dragging stages a Claude move; other harnesses ("codex|work") have none yet
      onMouseDown={(e) => {
        noTextSelect(e);
        if (!profileId.includes('|')) dragChat(e, profileId, chat.id, data, to);
      }}
      cells={[
        <input type="checkbox" class="cx" checked={on} aria-label={`Tick ${chat.title}`} onChange={(e) => tickBox(e, chat.id, picksOf(profileId, ticked, to))} />,
        <TreeTitle node={chat}>{chat.title}</TreeTitle>,
        <span class="tm">{chat.when}</span>,
        ...(to ? [] : [<span class="tm num">{bytes === undefined ? '—' : size(bytes)}</span>, <DriveCell mark={marksOf(profileId)?.(chat.id)} />]),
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
      {rows.map((chat) => <ChatLine key={chat.id} profileId={profileId} chat={chat} ticked={state.ticked} data={state.data!} bytes={state.sizes?.[chat.id]} to={to} />)}
    </TreeGroup>
  );
}

export function ChatList({ profileId, name, state, view, to }: { profileId: string; name: string; state: ProfileChats; view?: View; to?: ToPane }) {
  const empty = !view ? 'Reading chats…' : !view.total ? 'This profile has no chats.' : !view.shown ? 'No chat matches.' : '';
  useMirrorPins();
  useEffect(() => void loadSorts(), []);
  const mirror = to || !state.data ? null : mirrorMarks(profileId, state.data.chats);
  const mirrored = !!mirror;
  const marks = to ? undefined : marksOf(profileId);
  const kind = to ? 'from' : 'chats';
  useSelectionKeys(picksOf(profileId, state.ticked, to),
    JSON.stringify([profileId, state.search, state.show, state.projects, [...state.collapsed], sorts.value[kind]]));
  const keys = [undefined, 'title', 'active', ...(to ? [] : ['size', marks && 'drive']), ...(mirrored ? ['mirror'] : []), undefined];
  const values: Values<ChatRow> = {
    title: (c) => c.title,
    active: (c) => c.activity ?? 0,
    size: (c) => state.sizes?.[c.id],
    drive: marks && ((c) => driveRank[marks(c.id)!.tone]),
    mirror: mirror ? (c) => mirror.get(c.id) ?? '' : undefined,
  };
  const groups = view && sortGroups(view.groups, sorts.value[kind], values, state.data!.chats);
  return (
    <>
    <ListView id={to ? 'from' : 'chats'} label={to ? `From ${name}` : `Chats of ${name}`} cols={to ? fromCols : mirrored ? mirrorCols : cols} head={to ? fromHead : mirrored ? mirrorHead : head}
      sort={{ keys, choice: sorts.value[kind], onSort: (key) => toggleSort(kind, key) }}>
      {groups?.map((group) => <ProjectGroup key={group.project.key} profileId={profileId} group={group} state={state} narrowed={!!state.search.trim() || (state.show !== 'all' && !!marksOf(profileId))} to={to} />)}
      {empty && <div class="emp">{empty}</div>}
    </ListView>
    {!to && <RowMenu />}
    </>
  );
}
