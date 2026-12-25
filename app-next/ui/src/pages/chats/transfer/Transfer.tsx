// The Transfer view (sc13-sc17): the workspace splits into From (the selected profile) and To (the Move-to target). A drag or
// Move → stages a copy; the strip above applies it.
import { signal } from '@preact/signals';
import { useEffect } from 'preact/hooks';
import type { ChatRow } from '../../../bridge';
import { Icon } from '../../../components/Icon';
import { ListView, Row } from '../../../components/ListView';
import { MenuButton } from '../../../components/Menu';
import { TreeGroup, TreeTitle, unfold } from '../../../components/Tree';
import { harnesses, loadedAt, type ShellProfile } from '../../../shell/store';
import { busy } from '../actions/apply';
import { copied, markOf, staged, stageTo } from '../actions/staging';
import { hintOf, profileOf, whyNot } from '../actions/targets';
import { ChatList } from '../ChatList';
import { targetEntries, targetOf } from '../CommandBar';
import { sortGroups } from '../sort';
import { loadSorts, sorts, toggleSort } from '../sorts';
import { chatsId, openChats, stateOf, toggle, update, type ProfileChats } from '../store';
import { ProjectFilter } from '../Toolbar';
import { viewOf, type View } from '../view';
import { diffOf, markClass, markTip, markWords } from './compare';
import { sameProject, toPane, type ToPane } from './toTree';

/** The To pane's own project filter per target, remembered while the app runs. */
const toProjects = signal<Record<string, string[]>>({});

const label = (p: ShellProfile) => `${harnesses.find((h) => h.id === p.harness)!.label} · ${p.name}`;

// until the user chooses: the projects of the same name as the ones From is narrowed to
function chosenOf(target: string, from: ProfileChats, to: ToPane) {
  const own = toProjects.value[target];
  if (own) return own;
  const picked = from.data?.projects.filter((p) => from.projects.includes(p.key)) ?? [];
  return picked.flatMap((p) => sameProject(to.data.projects, p)?.key ?? []);
}

function ToLine({ profileId, from, chat, open, onFold }: { profileId: string; from: string; chat: ToPane['data']['chats'][number]; open: boolean; onFold: () => void }) {
  const s = staged.value;
  const coming = s.moves.some((m) => m.to === profileId && m.id === chat.id) || s.transfers.some((t) => t.to === profileOf(profileId)?.key && t.id === chat.id);
  const done = Object.entries(copied.value).some(([key, to]) => to === profileId && key.endsWith(`|${chat.id}`));
  const mark = coming ? 'staged' : done ? 'copied' : markOf(s, {}, profileId, chat.id);
  const onDisk = stateOf(profileId).data!.chats.some((c) => c.id === chat.id);
  // UI-58: the From chat of the same id; Claude to Claude only, whose lists are kept by plain ids
  const there = `${from}${profileId}`.includes('|') ? undefined : stateOf(from).data?.chats;
  const twin = there?.find((c) => c.id === chat.id);
  // UI-62: the same words as the From pane; only the tooltip has a direction
  const diff = !mark && twin ? diffOf(twin, chat) : undefined;
  return (
    <Row
      class={done && !coming ? 'cp' : mark ? `sg${onDisk ? '' : ' gs'}` : undefined}
      data-chat={chat.id}
      cells={[<TreeTitle node={chat} open={open} onToggle={onFold}>{chat.title}</TreeTitle>, <span class="tm">{chat.when}</span>, diff ? <span class={markClass(diff)} title={markTip(twin!, chat, there, stateOf(profileId).data!.chats)}>{markWords(diff)}</span> : <span class="mt" title={mark}>{mark}</span>]}
    />
  );
}

function ToList({ pane, from, name, chosen }: { pane?: ToPane; from: string; name: string; chosen: string[] }) {
  const state = pane && stateOf(pane.profile);
  const view = pane && viewOf(pane.data, chosen, '', new Set());
  useEffect(() => void loadSorts(), []);
  const groups = view && sortGroups(view.groups, sorts.value.to, { title: (c: ChatRow) => c.title, active: (c: ChatRow) => c.activity ?? 0 }, pane.data.chats);
  return (
    <ListView id="to" label={`To ${name}`} cols="minmax(160px,1fr) 78px 112px" head={['Title', 'Last active', 'State']}
      sort={{ keys: ['title', 'active', undefined], choice: sorts.value.to, onSort: (key) => toggleSort('to', key) }}>
      {groups?.map(({ project, rows }) => (
        <TreeGroup
          key={project.key}
          name={project.name}
          plain={!project.key}
          count={project.count}
          open={!state!.collapsed.has(project.key)}
          onToggle={() => update(pane!.profile, { collapsed: toggle(state!.collapsed, project.key) })}
        >
          {unfold(rows, state!.collapsed).map((chat) => <ToLine key={chat.id} profileId={pane!.profile} from={from} chat={chat}
            open={!state!.collapsed.has(chat.id)} onFold={() => update(pane!.profile, { collapsed: toggle(state!.collapsed, chat.id) })} />)}
        </TreeGroup>
      ))}
      {!view?.shown && <div class="emp">{!view ? 'Reading chats…' : view.total ? 'No chat matches.' : 'No chats here yet'}</div>}
    </ListView>
  );
}

export function Transfer({ profile, state, view }: { profile: ShellProfile; state: ProfileChats; view?: View }) {
  const target = targetOf(profile, state.target);
  const own = chatsId(profile);
  const at = loadedAt.value;
  useEffect(() => {
    if (target) void openChats(chatsId(target));
  }, [target?.key, at]);

  if (!target) return <div class="emp">Add another profile to transfer chats to.</div>;
  const to = chatsId(target);
  const data = stateOf(to).data;
  const pane = data && toPane(to, data);
  const chosen = pane ? chosenOf(to, state, pane) : [];
  const refs = (state.data?.chats ?? []).filter((c) => state.ticked.has(c.id)).map((c) => ({ id: c.id, title: c.title }));
  const why = whyNot(profile, target, refs.length);
  const move = () => {
    // what was skipped stays ticked, so that it is seen
    update(own, { ticked: new Set(stageTo(own, target, refs)) });
  };

  return (
    <div class="tv">
      <div class="pane">
        <div class="pnh">
          <span class="k2">From</span>
          <span class={`dot${profile.running ? ' run' : ''}`} aria-hidden="true" />
          <span>{label(profile)}</span>
          <span class="meta">{view ? `${view.total} chats` : ''}</span>
        </div>
        <ChatList profileId={own} name={profile.name} state={state} view={view} to={pane ?? { profile: to, data: { ...state.data!, chats: [], projects: [] } }} />
      </div>
      <div class="gut">
        <button type="button" class="btn" disabled={!refs.length || !!why || busy()} title={why ?? hintOf(profile, target)} onClick={move}>
          <Icon name="arrowRight" />
          Move{refs.length > 0 && ` ${refs.length}`}
        </button>
      </div>
      <div class="pane">
        <div class="pnh">
          <span class="k2">To</span>
          <MenuButton label={`Target: ${label(target)}`} class="btn" left entries={targetEntries(profile, target)}>
            {label(target)}
            <Icon name="chevD" small />
          </MenuButton>
          <ProjectFilter all={pane?.data.projects ?? []} chosen={chosen} choose={(projects) => (toProjects.value = { ...toProjects.value, [to]: projects })} />
          <span class="meta">{data ? `${data.chats.length} chats` : ''}</span>
        </div>
        <ToList pane={pane} from={own} name={label(target)} chosen={chosen} />
      </div>
    </div>
  );
}
