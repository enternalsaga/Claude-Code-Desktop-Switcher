// The Drive page: the chats other computers (and this one) pushed, where each came from and how it stands here.
import { useEffect, useRef, useState } from 'preact/hooks';
import type { DriveRow } from '../../bridge';
import { Icon, type IconName } from '../../components/Icon';
import { ListView, Row } from '../../components/ListView';
import { MenuButton, type MenuEntry } from '../../components/Menu';
import { openSetup, openSync } from '../../dialogs/sync/store';
import { loadedAt, profiles } from '../../shell/store';
import { clock } from '../../shell/time';
import { drive, loadStatus, needsAction, picked, problem, reading, refreshDrive, status } from './store';
import './drive.css';

const states: Record<string, [label: string, icon: IconName, tone: string]> = {
  UpToDate: ['Up to date', 'check', 'ok'],
  LocalNewer: ['Changed here, not pushed', 'push', 'push'],
  DriveNewer: ['Newer on Drive', 'pull', 'newer'],
  Diverged: ['Changed on both', 'warn', 'both'],
  NotHere: ['Only on Drive', 'drive', 'here'],
};
const harnessName: Record<string, string> = { claude: 'Claude', codex: 'Codex', agy: 'Antigravity' };

function toggle(key: string) {
  const next = new Set(picked.value);
  if (!next.delete(key)) next.add(key);
  picked.value = next;
}

function Line({ row }: { row: DriveRow }) {
  const [label, icon, tone] = states[row.status];
  const on = picked.value.has(row.chatKey);
  return (
    <Row
      class={on ? 'tk' : undefined}
      tabIndex={0}
      aria-selected={on}
      onClick={() => toggle(row.chatKey)}
      onKeyDown={(e) => {
        if (e.key !== 'Enter' && e.key !== ' ') return;
        e.preventDefault();
        toggle(row.chatKey);
      }}
      cells={[
        row.title,
        harnessName[row.harness] ?? row.harness,
        <span title={row.from}>{row.from}</span>,
        <span class="tm">{row.when}</span>,
        <span class={`ds ${tone}`}>
          <Icon name={icon} />
          {label}
        </span>,
      ]}
    />
  );
}

// the profile that has the first selected chat comes first
function pullTargets(rows: DriveRow[]): MenuEntry[] {
  const chosen = rows.filter((r) => picked.value.has(r.chatKey));
  const claude = profiles.value.filter((p) => p.harness === 'claude');
  const first = claude.find((p) => p.id === chosen[0]?.profileId);
  return (first ? [first, ...claude.filter((p) => p !== first)] : claude).map((p) => ({
    label: p.name,
    dot: p.running,
    keys: p.running ? 'running' : undefined,
    onSelect: () => openSync({ profileId: p.id, tab: 'pull', keys: chosen.map((r) => r.chatKey), ticked: [] }),
  }));
}

export function DrivePage() {
  const [onlyNeeded, setOnlyNeeded] = useState(false);
  const [harness, setHarness] = useState('');
  const [search, setSearch] = useState('');
  useEffect(() => void loadStatus(), []);
  // F5 reads Drive again, not the first showing of the page: nothing is read until it is asked for
  const at = loadedAt.value;
  const seen = useRef(at);
  useEffect(() => {
    if (seen.current === at) return;
    seen.current = at;
    void refreshDrive();
  }, [at]);

  const now = status.value;
  const view = drive.value;
  const all = view?.rows ?? [];
  const need = all.filter(needsAction).length;
  const q = search.trim().toLowerCase();
  const rows = all.filter((r) => (!onlyNeeded || needsAction(r)) && (!harness || r.harness === harness) && (!q || r.title.toLowerCase().includes(q)));
  const setUp = now && now.state === 'none';
  const empty = setUp ? '' : reading.value ? 'Reading Drive…' : now?.state === 'unavailable' ? 'The sync folder is not there. Is Google Drive running?'
    : !view ? 'Press Refresh to read Drive and the chats on this computer.' : !all.length ? 'No chats on Drive yet. Push one from a Chats list.' : !rows.length ? 'Nothing matches the filter.' : '';
  const canPull = rows.some((r) => picked.value.has(r.chatKey) && r.harness === 'claude');

  return (
    <>
      <div class="ph">
        <div class="tl">
          <h1>Drive</h1>
          <div class="meta">{now?.where ? `${now.where} · This machine: ${now.machine}` : now ? 'Not set up on this machine' : ''}</div>
        </div>
        <span class="ld">{view ? `Refreshed ${clock(new Date(view.refreshedAt))}` : ''}</span>
        <button type="button" class="ib bd" aria-label="Refresh Drive (F5)" title="Refresh Drive (F5)" disabled={reading.value} onClick={() => void refreshDrive()}>
          <Icon name="refresh" />
        </button>
        <button type="button" class="ib bd" aria-label="Drive settings" title="Drive settings" onClick={openSetup}>
          <Icon name="gear" />
        </button>
      </div>
      <div class="tool">
        <div class="seg" role="group" aria-label="Show">
          <button type="button" aria-pressed={!onlyNeeded} onClick={() => setOnlyNeeded(false)}>
            All
          </button>
          <button type="button" aria-pressed={onlyNeeded} onClick={() => setOnlyNeeded(true)}>
            Needs action ({need})
          </button>
        </div>
        <select class="cmb" aria-label="Harness" value={harness} onChange={(e) => setHarness(e.currentTarget.value)}>
          <option value="">Harness: All</option>
          {Object.entries(harnessName).map(([id, name]) => <option value={id}>{name}</option>)}
        </select>
        <label class="srch">
          <Icon name="search" />
          <input type="search" placeholder="Search Drive" aria-label="Search Drive" value={search} onInput={(e) => setSearch(e.currentTarget.value)} />
        </label>
      </div>
      {problem.value && (
        <div class="msg err stx" role="alert">
          <Icon name="warn" />
          <span class="tx">{problem.value}</span>
        </div>
      )}
      <ListView id="drive" label="Chats on Drive" cols="minmax(0,1.4fr) 80px minmax(0,1fr) 96px 196px" head={['Title', 'Harness', 'From', 'Last active', 'On this machine']}>
        {setUp && (
          <div class="emp">
            <p>Chats are encrypted on this computer and kept in a folder on your Google Drive. Computers with the same passphrase can pull them.</p>
            <button type="button" class="btn pri" onClick={openSetup}>
              Set up Drive sync…
            </button>
          </div>
        )}
        {rows.map((row) => <Line key={row.chatKey} row={row} />)}
        {empty && <div class="emp">{empty}</div>}
      </ListView>
      <div class="bar">
        {canPull ? (
          <MenuButton label="Pull to…" class="btn" up left entries={pullTargets(rows)}>
            <Icon name="pull" />
            Pull to…
          </MenuButton>
        ) : (
          <button type="button" class="btn" aria-disabled="true" title="Select a Claude chat first">
            <Icon name="pull" />
            Pull to…
          </button>
        )}
      </div>
      <div class="ss" role="status">
        <span class="sst">{view ? `${all.length} chats on Drive · ${need} need action` : ''}</span>
      </div>
    </>
  );
}
