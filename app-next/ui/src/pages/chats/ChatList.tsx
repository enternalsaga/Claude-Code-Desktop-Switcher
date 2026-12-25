// The tree of the profile's chats: project groups, chats under the chat that started them, a tick per row.
import { useEffect } from 'preact/hooks';
import type { ChatRow, ChatsListResult } from '../../bridge';
import { Icon } from '../../components/Icon';
import { ListView, Row } from '../../components/ListView';
import { clickRow, lit, noTextSelect, tickBox, useSelectionKeys, type Picks } from '../../components/selection';
import { TreeGroup, TreeTitle, unfold } from '../../components/Tree';
import { dragChat } from './actions/gestures';
import { askRename, cliMenu, editing, useRenameKey } from './actions/renaming';
import { NameInput } from './actions/NameInput';
import { size } from '../../shell/format';
import { diffOf, markClass, markTip, markWords } from './transfer/compare';
import type { Pair, PairRow } from './transfer/pair';
import type { ToPane } from './transfer/toTree';
import { copied, markOf, staged } from './actions/staging';
import { driveWords, marksFor, type Mark, type Tone } from './driveStatus';
import { harnessOfAll, listOf, type Harness, type MergedRow } from './all';
import { CodexArchiveDialog } from './actions/CodexArchive';
import { RelocateDialog, startRelocate } from './actions/Relocate';
import { RowMenu } from './mirror/RowMenu';
import { OrcaMark } from '../storage/Orca';
import { mirrorMarks, openRowMenu, ownerOf, useMirrorPins } from './mirror/store';
import { onTitle, type RenameTarget } from './rename';
import { useRowKey } from './actions/pickKeys';
import { storageEntries } from './actions/storage';
import { hideNotice, showNotice } from '../../shell/store';
import { storageBlock } from './all';
import { sortGroups, type Values } from './sort';
import { loadSorts, sorts, toggleSort } from './sorts';
import { toggle, update, type ProfileChats } from './store';
import type { Group, View } from './view';

const cols = '30px minmax(200px,1fr) 84px 72px 150px 190px';
// over its numbers, which are right-aligned
const sizeHead = <span class="num">Size</span>;
const head = ['', 'Title', 'Last active', sizeHead, 'Drive', 'Move to'];
// with a pinned chat in the list there is a Mirror column too
const mirrorCols = '30px minmax(200px,1fr) 84px 72px 130px 160px 110px';
const mirrorHead = ['', 'Title', 'Last active', sizeHead, 'Drive', 'Mirror', 'Move to'];
// the From pane of the Transfer view: half a window, so its Title asks for less
const fromCols = '30px minmax(160px,1fr) 78px 112px';
const fromHead = ['', 'Title', 'Last active', 'To'];
// UI-63: the one table of the Transfer view of two Claude profiles, each side's time under its name
const pairCols = '30px minmax(180px,1fr) 104px 104px 170px';
const activeIn = (name: string) => <span title={`Active in ${name}`}>Active in {name}</span>;

// the merged list says whose each chat is and where it was made
const allCols = '30px minmax(200px,1fr) 90px 64px 78px 64px 110px 90px';
const allHead = ['', 'Title', 'Profile', 'Source', 'Last active', sizeHead, 'Drive', 'Move to'];
const allMirrorCols = '30px minmax(180px,1fr) 90px 64px 78px 64px 110px 120px 90px';
const allMirrorHead = ['', 'Title', 'Profile', 'Source', 'Last active', sizeHead, 'Drive', 'Mirror', 'Move to'];

// where a row of the list on screen lives: in a merged list, its own profile's list
function own(list: string, chat: ChatRow) {
  const harness = harnessOfAll(list);
  if (!harness) return { list, id: chat.id, profile: true };
  const row = chat as MergedRow;
  return { list: listOf(harness, row.profileId), id: row.chatId, profile: !!row.profileId };
}

const targetOf = (list: string, chat: ChatRow) => {
  const at = own(list, chat);
  return { profileId: at.profile ? ownerOf(at.list).profileId : '', chatId: at.id, title: chat.title };
};

// a command-line row has no profile and so no mirror menu
function openCliMenu(e: MouseEvent, list: string, chat: ChatRow) {
  e.preventDefault();
  const row = (e.currentTarget as HTMLElement).getBoundingClientRect();
  // the Menu key sends no pointer position
  const [x, y] = e.clientX || e.clientY ? [e.clientX, e.clientY] : [row.left + 40, row.bottom];
  cliMenu.value = { x, y, target: targetOf(list, chat) };
}

// A click on a row's body moves the keys to it: the drag keeps the mousedown from doing so, and F2 would go on meaning
// whatever was focused before, the sidebar profile
function pickRow(e: MouseEvent, id: string, list: string) {
  clickRow(e, id, list);
  if (!(e.target as Element).closest('input,button,a')) (e.currentTarget as HTMLElement).focus();
}

// Del is the Delete… of ⋯ More and the row menu: the same plan, confirmation and guards, never a delete without them
function askDelete(harness: Harness, targets: RenameTarget[], why?: string) {
  const entry = storageEntries(harness, targets, why).find((e) => typeof e === 'object' && 'icon' in e && e.icon === 'trash');
  if (!entry || typeof entry !== 'object' || !('icon' in entry)) return;
  if (entry.disabled) return showNotice({ id: 'delete-block', kind: 'info', text: entry.disabled, dismiss: () => hideNotice('delete-block') });
  hideNotice('delete-block');
  entry.onSelect?.();
}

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

function ChatLine({ profileId, chat, ticked, data, bytes, to, pair, mirror, mark: drive, open, onFold, harness }: { profileId: string; chat: ChatRow; ticked: Set<string>; data: ChatsListResult; bytes?: number; to?: ToPane; pair?: Pair; mirror: Map<string, string> | null; mark?: Mark; open: boolean; onFold?: () => void; harness: Harness }) {
  const merged = harnessOfAll(profileId) ? (chat as MergedRow) : undefined;
  const at = own(profileId, chat);
  const live = mirror?.get(at.id);
  const on = ticked.has(chat.id);
  const mark = at.profile ? markOf(staged.value, copied.value, at.list, at.id, !!to) : '';
  // UI-58, UI-62, UI-63: where nothing is staged on either side, the merged table says what a move would change there,
  // once the target's list is read
  const twin = pair && (chat as PairRow).there;
  const theirs = !mark && pair ? markOf(staged.value, {}, pair.id, chat.id, true) : '';
  const waiting = theirs ? `${pair!.name}: ${theirs}` : mark;
  const diff = !waiting && pair?.there ? diffOf(chat, twin) : undefined;
  const name = editing.value;
  const typing = name?.list === (to ? 'from' : 'chats') && name.row === chat.id ? name : undefined;
  return (
    <Row
      class={`${mark.startsWith('✓') ? 'cp' : mark ? 'sg' : ''}${lit(to ? 'from' : 'chats', chat.id) ? ' hl' : ''}`}
      data-chat={merged ? undefined : chat.id}
      data-sel={chat.id}
      tabIndex={-1}
      onClick={(e) => pickRow(e, chat.id, to ? 'from' : 'chats')}
      onDblClick={(e) => { if (onTitle(e.target as Element)) askRename(harness, [targetOf(profileId, chat)]); }}
      onContextMenu={to ? undefined : (e) => (at.profile ? void openRowMenu(e, at.list, { id: at.id, title: chat.title }) : openCliMenu(e, profileId, chat))}
      // dragging stages a Claude move; a Codex chat ("codex|work") can only be dropped on a folder, to relocate it
      onMouseDown={(e) => {
        if (typing) return;
        noTextSelect(e);
        if (!merged && (!to || !profileId.includes('|'))) dragChat(e, profileId, chat.id, data, to);
      }}
      cells={[
        <input type="checkbox" class="cx" checked={on} aria-label={`Tick ${chat.title}`} onChange={(e) => tickBox(e, chat.id, picksOf(profileId, ticked, to))} />,
        <TreeTitle node={chat} open={open} onToggle={onFold}>{typing ? <NameInput {...typing} /> : <>{chat.title}<OrcaMark id={at.id} />{chat.hiddenInDesktop && (
          <span class="tm" title="Claude Desktop may not show this chat: its parent link was written by an older SessionJanus."> <Icon name="warn" /></span>
        )}</>}</TreeTitle>,
        ...(merged ? [<span title={merged.profileName}>{merged.profileName || '—'}</span>, <span>{merged.source}</span>] : []),
        <span class="tm">{chat.when}</span>,
        ...(pair ? [<span class="tm">{twin?.when ?? '—'}</span>] : []),
        ...(to ? [] : [<span class="tm num">{bytes === undefined ? '—' : size(bytes)}</span>, <DriveCell mark={drive} />]),
        ...(mirror ? [<span class="mt" title={live}>{live}</span>] : []),
        diff ? <span class={markClass(diff)} title={markTip(chat, twin, data.chats, pair!.there!.chats)}>{markWords(diff)}</span> : <span class="mt" title={waiting}>{waiting}</span>,
      ]}
    />
  );
}

// UI-63: a chat only the target has. No data-sel and no data-chat: no tick, key or drag reaches it
function OnlyLine({ pair, source, chat, open, onFold }: { pair: Pair; source: string; chat: PairRow; open: boolean; onFold?: () => void }) {
  const theirs = markOf(staged.value, {}, pair.id, chat.id, true);
  const tip = `Only in ${pair.name}. Last active there: ${chat.there!.when}. Swap ⇄ to move it to ${source}.`;
  return (
    <Row
      class="mu"
      title={tip}
      cells={[
        <span />,
        <TreeTitle node={chat} open={open} onToggle={onFold}>{chat.title}</TreeTitle>,
        <span class="tm">—</span>,
        <span class="tm">{chat.there!.when}</span>,
        theirs ? <span class="mt" title={tip}>{`${pair.name}: ${theirs}`}</span> : <span class="tm" title={tip}>only in {pair.name}</span>,
      ]}
    />
  );
}

function ProjectGroup({ profileId, name, group, state, narrowed, to, pair, mirror, marks, harness }: { profileId: string; name: string; group: Group; state: ProfileChats; narrowed: boolean; to?: ToPane; pair?: Pair; mirror: Map<string, string> | null; marks?: (id: string) => Mark | undefined; harness: Harness }) {
  const { project, rows } = group;
  // every chat drawn in the group, not only those the filters leave on screen
  const relocate = project.missing && !to && harness !== 'agy'
    ? { label: 'Relocate…', onSelect: () => void startRelocate(harness, state.data!.chats.filter((c) => c.project === project.key).map((c) => targetOf(profileId, c))) }
    : undefined;
  // a search opens every group, so that no match stays out of sight
  const open = narrowed || !state.collapsed.has(project.key);
  return (
    <TreeGroup
      name={project.name}
      plain={!project.key}
      folder={to ? undefined : project.key}
      count={narrowed ? `${rows.length} of ${project.count}` : project.count}
      note={project.missing ? '(folder not found)' : undefined}
      action={relocate}
      open={open}
      onToggle={() => update(profileId, { collapsed: toggle(state.collapsed, project.key) })}
    >
      {/* a search opens every chat too: what it found may be under a closed one */}
      {(narrowed ? rows : unfold(rows, state.collapsed)).map((chat) => {
        const fold = { open: narrowed || !state.collapsed.has(chat.id), onFold: narrowed ? undefined : () => update(profileId, { collapsed: toggle(state.collapsed, chat.id) }) };
        return (chat as PairRow).only
          ? <OnlyLine key={chat.id} pair={pair!} source={name} chat={chat} {...fold} />
          : <ChatLine key={chat.id} profileId={profileId} chat={chat} ticked={state.ticked} data={state.data!} bytes={state.sizes?.[chat.id]} to={to} pair={pair} mirror={mirror} mark={marks?.(chat.id)} harness={harness} {...fold} />;
      })}
    </TreeGroup>
  );
}

/** `to` makes it the From list of the Transfer view; `pair` makes that the merged table of UI-63. */
export function ChatList({ profileId, name, state, view, to, pair }: { profileId: string; name: string; state: ProfileChats; view?: View; to?: ToPane; pair?: Pair }) {
  const all = harnessOfAll(profileId);
  const empty = !view ? 'Reading chats…' : !view.total ? (all ? 'There are no chats.' : 'This profile has no chats.') : !view.shown ? 'No chat matches.' : '';
  useMirrorPins();
  useEffect(() => void loadSorts(), []);
  const mirror = to || !state.data ? null
    : all ? mirrorMarks(listOf(all, ''), (state.data.chats as MergedRow[]).map((c) => ({ id: c.chatId })))
    : mirrorMarks(profileId, state.data.chats);
  const mirrored = !!mirror;
  const marks = to || !state.data ? undefined : marksFor(profileId, state.data.chats);
  const kind = to ? 'from' : 'chats';
  const harness = all ?? ownerOf(profileId).harness;
  useRenameKey(kind, harness, (id) => {
    const chat = state.data?.chats.find((c) => c.id === id);
    return chat && targetOf(profileId, chat);
  });
  useRowKey('Delete', kind, state.ticked, (rows) => {
    const data = state.data;
    // Antigravity's chats have no Delete here
    if (!data || harness === 'agy') return;
    const why = all ? storageBlock(data.chats as MergedRow[], new Set(rows)) : undefined;
    askDelete(harness, data.chats.filter((c) => rows.includes(c.id)).map((c) => targetOf(profileId, c)), why);
  });
  useSelectionKeys(picksOf(profileId, state.ticked, to),
    JSON.stringify([profileId, state.search, state.show, state.projects, state.sources, [...state.collapsed], sorts.value[kind]]));
  const keys = [undefined, 'title', ...(all ? ['profile', 'source'] : []), 'active', ...(pair ? ['there'] : []), ...(to ? [] : ['size', marks && 'drive']), ...(mirrored ? ['mirror'] : []), undefined];
  const values: Values<ChatRow> = {
    title: (c) => c.title,
    // in the merged table a row may have no time on one side, which sorts last
    active: pair ? (c) => c.activity ?? undefined : (c) => c.activity ?? 0,
    there: pair && ((c) => (c as PairRow).there?.activity ?? undefined),
    size: (c) => state.sizes?.[c.id],
    drive: marks && ((c) => driveRank[marks(c.id)!.tone]),
    mirror: mirror ? (c) => mirror.get(own(profileId, c).id) ?? '' : undefined,
    profile: (c) => (c as MergedRow).profileName,
    source: (c) => (c as MergedRow).source,
  };
  const groups = view && sortGroups(view.groups, sorts.value[kind], values, (pair?.data ?? state.data!).chats);
  return (
    <>
    <ListView id={to ? 'from' : 'chats'} label={to ? `From ${name}` : `Chats of ${name}`} cols={pair ? pairCols : to ? fromCols : all ? (mirrored ? allMirrorCols : allCols) : mirrored ? mirrorCols : cols}
      head={pair ? ['', 'Title', activeIn(name), activeIn(pair.name), 'State'] : to ? fromHead : all ? (mirrored ? allMirrorHead : allHead) : mirrored ? mirrorHead : head}
      sort={{ keys, choice: sorts.value[kind], onSort: (key) => toggleSort(kind, key) }}>
      {groups?.map((group) => <ProjectGroup key={group.project.key} profileId={profileId} name={name} group={group} state={state} narrowed={!!state.search.trim() || (state.show === 'move' ? !!to : state.show !== 'all' && !!marks) || state.sources.length > 0} to={to} pair={pair} mirror={mirror} marks={marks} harness={harness} />)}
      {empty && <div class="emp">{empty}</div>}
    </ListView>
    {!to && <RowMenu />}
    {!to && <CodexArchiveDialog />}
    {!to && <RelocateDialog />}
    </>
  );
}
