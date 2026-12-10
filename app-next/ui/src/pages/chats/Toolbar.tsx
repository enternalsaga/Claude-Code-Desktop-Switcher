// Above the list: view, Show filter, project filter, search, and when the list was read.
import type { ChatProject } from '../../bridge';
import { Icon } from '../../components/Icon';
import { MenuButton, type MenuEntry } from '../../components/Menu';
import { refresh as refreshShell } from '../../shell/store';
import { clock } from '../../shell/time';
import { update, type ProfileChats, type Refresh } from './store';

const driveLater = 'Drive sync comes in a later version';
const shows = ['All', 'Needs action', 'Not on Drive', 'On Drive'];

const nameOf = (p: ChatProject | undefined) => p?.name ?? '?';

function ProjectFilter({ profileId, state }: { profileId: string; state: ProfileChats }) {
  const all = state.data?.projects ?? [];
  const chosen = state.projects;
  const names = chosen.map((key) => nameOf(all.find((p) => p.key === key)));
  const label = !chosen.length ? 'All projects' : chosen.length === 1 ? `Project: ${names[0]}` : `Project: ${chosen.length} selected`;
  const choose = (projects: string[]) => update(profileId, { projects });
  // by last activity, as the tree has them; the chats without a folder come last
  const ordered = [...all.filter((p) => p.key), ...all.filter((p) => !p.key)];
  const entries: MenuEntry[] = [
    { label: 'All projects', checked: !chosen.length, stay: true, onSelect: () => choose([]) },
    'separator',
    { head: 'By last activity' },
    ...ordered.map((p) => ({
      label: p.name,
      sub: p.key || undefined,
      keys: String(p.count),
      checked: chosen.includes(p.key),
      stay: true,
      onSelect: () => choose(chosen.includes(p.key) ? chosen.filter((k) => k !== p.key) : [...chosen, p.key]),
    })),
  ];
  return (
    <span class={`pj${chosen.length ? ' on' : ''}`}>
      <MenuButton label={chosen.length ? `Project: ${names.join(', ')}` : 'Filter by project'} class="btn" left search={ordered.length > 8 ? 'Search projects' : undefined} entries={entries}>
        <Icon name="folder" />
        <span class="pjl">{label}</span>
        <Icon name="chevD" small />
      </MenuButton>
      {chosen.length > 0 && (
        <button type="button" class="ib pjx" aria-label="Clear project filter" title="Clear project filter" onClick={() => choose([])}>
          <Icon name="x" />
        </button>
      )}
    </span>
  );
}

function Progress({ refresh }: { refresh: Refresh }) {
  const { done, total, cancel } = refresh;
  return (
    <span class="prog" role="status">
      {total ? `Refreshing… ${done} of ${total}` : 'Refreshing…'}
      <span class="pbar">
        <i style={{ width: `${total ? Math.round((100 * done) / total) : 0}%` }} />
      </span>
      <button type="button" class="ib" aria-label="Cancel refresh" title="Cancel refresh" onClick={cancel}>
        <Icon name="x" />
      </button>
    </span>
  );
}

function Loaded({ at }: { at?: string | null }) {
  return (
    <>
      <span class="ld" role="status">
        {at ? `Loaded ${clock(new Date(at))}` : ''}
      </span>
      <button type="button" class="ib bd" aria-label="Refresh (F5)" title="Refresh (F5)" onClick={() => void refreshShell()}>
        <Icon name="refresh" />
      </button>
    </>
  );
}

export function Toolbar({ profileId, state }: { profileId: string; state: ProfileChats }) {
  return (
    <div class="tool">
      <div class="seg" role="group" aria-label="View">
        <button type="button" aria-pressed="true">
          List
        </button>
        <button type="button" aria-pressed="false" aria-disabled="true" title="Available in a later version">
          Transfer
        </button>
      </div>
      <select class="cmb" aria-label="Show">
        {shows.map((show) => (
          <option disabled={show !== 'All'} title={show === 'All' ? undefined : driveLater}>
            Show: {show}
          </option>
        ))}
      </select>
      <ProjectFilter profileId={profileId} state={state} />
      <label class="srch">
        <Icon name="search" />
        <input type="search" placeholder="Search chats" aria-label="Search chats" value={state.search} onInput={(e) => update(profileId, { search: e.currentTarget.value })} />
      </label>
      {state.refresh ? <Progress refresh={state.refresh} /> : <Loaded at={state.data?.loadedAt} />}
    </div>
  );
}
