// The Storage page: what every session takes on disk, per profile and one by one, and what has been archived (sc09).
import { useEffect, useState } from 'preact/hooks';
import type { StorageProfileRow, StorageRow } from '../../bridge';
import { Icon } from '../../components/Icon';
import { ListView, Row } from '../../components/ListView';
import { clickRow, hiddenOf, lit, noTextSelect, tickBox, tickedText, useSelectionKeys, type Picks } from '../../components/selection';
import { size } from '../../shell/format';
import { storageAsked } from '../../shell/store';
import { clock } from '../../shell/time';
import { sortBy } from '../chats/sort';
import { loadSorts, sorts, toggleSort } from '../chats/sorts';
import { useRowKey } from '../chats/actions/pickKeys';
import { SourceFilter } from '../chats/Toolbar';
import {
  archived, cancelScan, includeRecent, loadTarget, problem, progress, readingArchived, scan, scanning, show, showArchived,
  showQuarantine, startScan, target, tickable, ticked, toggleInclude,
} from './store';
import { Quarantine } from './Quarantine';
import { OrcaMark, useOrcaLabels, useOrcaSize } from './Orca';
import { CompactMark, loadCompacted, planCompact } from './Compact';
import { ActionDialogs, ArchivedActions, ChangeTarget, LiveActions } from './actions/Actions';
import { storageMenu, StorageMore, StorageRowMenu } from './actions/RowMenu';
import { type Filter, matches, noFilter, ofHarness, orcaProfileRow, profileOptions, sortValues, sourceOptions } from './filter';
import { notice, planLive, rowId, selected } from './actions/store';
import './storage.css';

const harnessName: Record<string, string> = { claude: 'Claude', codex: 'Codex', antigravity: 'Antigravity', gemini: 'Gemini CLI' };

const day = (iso: string) => (iso ? new Date(iso).toLocaleString('sv-SE', { dateStyle: 'short', timeStyle: 'short' }) : '');

const stateText = (r: StorageRow) =>
  r.state === 'unreadable' ? 'Unreadable' : r.state !== 'recent' ? 'Idle' : includeRecent.value ? 'Recent (included)' : 'Recent';

const picks = (): Picks => ({ list: 'storage', set: ticked.value, save: (next) => (ticked.value = next) });

function Session({ row }: { row: StorageRow }) {
  const on = ticked.value.has(row.key);
  const open = tickable(row);
  const unreadable = row.state === 'unreadable' ? 'The database of this profile could not be read, so what belongs to this session is not known.' : undefined;
  return (
    <Row
      class={`${open ? '' : 'mu'}${lit('storage', row.key) ? ' hl' : ''}`}
      title={unreadable}
      // a session that cannot be ticked is not part of a range
      data-sel={open ? row.key : undefined}
      onClick={open ? (e) => clickRow(e, row.key, 'storage') : undefined}
      onMouseDown={noTextSelect}
      onContextMenu={(e) => {
        e.preventDefault();
        const box = (e.currentTarget as HTMLElement).getBoundingClientRect();
        // the Menu key sends no pointer position
        const [x, y] = e.clientX || e.clientY ? [e.clientX, e.clientY] : [box.left + 40, box.bottom];
        storageMenu.value = { x, y, row };
      }}
      cells={[
        <input type="checkbox" class="cx" checked={on} disabled={!open} aria-label={`Tick ${row.title}`}
          onChange={(e) => tickBox(e, row.key, picks())} />,
        <span title={row.title}>{row.title}<OrcaMark id={row.key} /></span>,
        harnessName[row.harness] ?? row.harness,
        <span title={row.source}>{row.source}</span>,
        row.profiles.join(', ') || 'CLI only',
        <span class="tm">{size(row.bytes)}<CompactMark id={row.key} /></span>,
        <span class="tm">{row.when}</span>,
        row.folder || 'no folder',
        row.archived ? `${stateText(row)} · archived` : stateText(row),
      ]}
    />
  );
}

function ProfileTable({ rows, orca }: { rows: StorageProfileRow[]; orca: ReturnType<typeof orcaProfileRow> }) {
  return (
    <ListView id="storage-profiles" label="Storage by profile" cols="minmax(0,1fr) 110px 80px 90px 90px 90px"
      head={['Profile', 'Harness', <span class="num">Sessions</span>, <span class="num">Size</span>, <span class="num">Shared</span>, <span class="num">App data</span>]}>
      {rows.map((p) => (
        <Row
          key={`${p.harness}/${p.name}`}
          cells={[
            p.name,
            harnessName[p.harness] ?? p.harness,
            <span class="tm num">{p.sessions}</span>,
            <span class="tm num">{size(p.bytes)}</span>,
            <span class="tm num">{p.shared ? size(p.shared) : '—'}</span>,
            <span class="tm num">{p.appData ? size(p.appData) : '—'}</span>,
          ]}
        />
      ))}
      {orca && (
        <Row
          key="orca"
          title="The chats of Orca's workers and Orca's worktrees. These chats are also counted in their own profile rows."
          cells={[
            'Orca',
            'Orca',
            <span class="tm num">{orca.sessions}</span>,
            <span class="tm num">{orca.bytes === null ? '…' : size(orca.bytes)}</span>,
            <span class="tm num">—</span>,
            <span class="tm num">—</span>,
          ]}
        />
      )}
    </ListView>
  );
}

function Select({ label, value, options, onPick }: { label: string; value: string; options: [string, string][]; onPick: (v: string) => void }) {
  return (
    <select class="cmb" aria-label={label} value={value} onChange={(e) => onPick(e.currentTarget.value)}>
      {options.map(([id, name]) => <option value={id}>{`${label}: ${name}`}</option>)}
    </select>
  );
}

const harnesses: [string, string][] = [['', 'All'], ...Object.entries(harnessName), ['orca', 'Orca']];

function Live({ filter, orca }: { filter: Filter; orca: Set<string> }) {
  const view = scan.value;
  const all = view?.sessions ?? [];
  // with no choice the order is the host's: biggest first
  const choice = sorts.value.storage;
  const rows = sortBy(all.filter((r) => matches(r, filter, orca)), choice, sortValues);
  const empty = scanning.value && !view ? 'Measuring the sessions…' : !view ? 'Not scanned yet. Press Scan to measure the sessions.'
    : !all.length ? 'No sessions on this computer.' : !rows.length ? 'Nothing matches the filter.' : '';
  useSelectionKeys(picks(), JSON.stringify([filter, choice, orca.size]));
  // Del is the Delete… button, for the picked rows
  useRowKey('Delete', 'storage', ticked.value, (keys) => void planLive('delete', keys));
  return (
    <ListView id="storage" label="Sessions" cols="30px minmax(160px,1fr) 84px 76px 120px 70px 80px minmax(0,176px) 76px"
      head={['', 'Title', 'Harness', 'Source', 'Profiles', <span class="num">{choice ? 'Size' : 'Size ▼'}</span>, 'Last active', 'Folder', 'State']}
      sort={{ keys: [undefined, 'title', undefined, 'source', undefined, undefined, 'active'], choice, onSort: (key) => toggleSort('storage', key) }}>
      {rows.map((row) => <Session key={row.key} row={row} />)}
      {empty && <div class="emp">{empty}</div>}
    </ListView>
  );
}

function Archived({ filter, orca }: { filter: Filter; orca: Set<string> }) {
  const view = archived.value;
  const live = new Set(scan.value?.sessions.map((r) => r.key));
  const q = filter.search.trim().toLowerCase();
  const all = view?.rows ?? [];
  const found = all.filter((r) => ofHarness(r.key, r.harness, filter.harness, orca) && (!q || r.title.toLowerCase().includes(q)));
  // the choice of the Storage table: here only the title is a column of it
  const rows = sortBy(found, sorts.value.storage, { title: (r) => r.title });
  const empty = readingArchived.value && !view ? 'Reading the archives…' : !all.length ? 'Nothing has been archived.' : !rows.length ? 'Nothing matches the filter.' : '';
  return (
    <ListView id="storage-archived" label="Archived sessions" cols="minmax(0,1fr) 84px 70px 70px 130px 170px 70px"
      head={['Title', 'Harness', <span class="num">Size</span>, <span class="num">Saved</span>, 'Archived', 'Where', 'Status']}
      sort={{ keys: ['title'], choice: sorts.value.storage, onSort: (key) => toggleSort('storage', key) }}>
      {rows.map((r) => (
        <Row
          key={rowId(r)}
          title={r.key}
          class={selected.value && rowId(selected.value) === rowId(r) ? 'hl' : undefined}
          tabIndex={0}
          onClick={() => (selected.value = r)}
          onKeyDown={(e) => {
            if (e.key === 'Enter' || e.key === ' ') selected.value = r;
          }}
          cells={[
            r.title,
            harnessName[r.harness] ?? r.harness,
            <span class="tm num">{size(r.bytes)}</span>,
            <span class="tm num">{size(r.saved)}</span>,
            <span class="tm">{day(r.archivedAt)}</span>,
            r.source === 'local' ? 'Local folder' : r.source === 'drive' ? 'Drive (this machine)' : `Drive (${r.source})`,
            live.has(r.key) ? 'Live' : 'Archived',
          ]}
        />
      ))}
      {empty && <div class="emp">{empty}</div>}
    </ListView>
  );
}

export function StoragePage() {
  const [chosenFilter, setFilter] = useState<Filter>(noFilter);
  const set = (part: Partial<Filter>) => setFilter((f) => ({ ...f, ...part }));
  useEffect(() => void loadTarget(), []);
  useEffect(() => void loadSorts(), []);
  const asked = storageAsked.value;
  useEffect(() => {
    if (asked === null) return;
    storageAsked.value = null;
    show(asked === 'archive' ? 'archived' : 'live');
    // 'compact': the chats idle long enough, which "Compact idle chats…" then takes
    setFilter({ ...noFilter, harness: asked === 'gemini' ? 'gemini' : '', idleDays: asked === 'compact' ? 30 : 0 });
  }, [asked]);

  const view = scan.value;
  useEffect(() => void loadCompacted(), [view?.scannedAt]);
  const orca = useOrcaLabels(view?.scannedAt);
  const worktrees = useOrcaSize(view?.scannedAt);
  const old = showArchived.value;
  const held = showQuarantine.value;
  const profiles = profileOptions(view?.sessions ?? []);
  const sources = sourceOptions(view?.sessions ?? []);
  // a source the last scan no longer has would hide every row with no entry to untick
  const filter = { ...chosenFilter, sources: chosenFilter.sources.filter((s) => sources.includes(s)) };
  const chosen = (view?.sessions ?? []).filter((r) => ticked.value.has(r.key));
  const listed = (view?.sessions ?? []).filter((r) => matches(r, filter, orca));
  const shown = listed.length;
  const hidden = hiddenOf(new Set(chosen.map((r) => r.key)), listed.map((r) => r.key));
  const meta = !view ? 'Not scanned yet'
    : `Last scan ${clock(new Date(view.scannedAt))} (${view.files.toLocaleString('en-US')} files, ${view.seconds.toFixed(1)} s)${view.cancelled ? ' - stopped early' : ''} · ${view.sessions.length} sessions, ${size(view.bytes)} (shared counted once)`;
  const warnings = [...(view?.warnings ?? []), ...(old ? archived.value?.notes ?? [] : [])];
  const at = progress.value;

  return (
    <>
      <div class="ph">
        <div class="tl">
          <h1>Storage</h1>
          <div class="meta">{meta}</div>
        </div>
        <span class="meta">
          Archive to <span class="tm stto">{target.value === undefined ? '…' : target.value ?? 'not chosen yet'}</span>
        </span>
        <ChangeTarget />
        <button type="button" class="btn" disabled={!view || old || held} title="Compresses the ticked chats, or else every chat shown, that were idle for 30 days"
          onClick={() => void planCompact((chosen.length ? chosen : listed).map((r) => r.key), true)}>
          <Icon name="layers" />
          Compact idle chats…
        </button>
        <button type="button" class="btn" disabled={scanning.value} onClick={() => void startScan()}>
          <Icon name="refresh" />
          Scan
        </button>
        <button type="button" class="btn" disabled={!scanning.value} onClick={cancelScan}>
          <Icon name="stop" />
          Stop
        </button>
      </div>
      {view && !held && <ProfileTable rows={view.profiles} orca={orcaProfileRow(view.sessions, orca, worktrees)} />}
      {!held && <div class="tool stfilters">
        <Select label="Harness" value={filter.harness} options={harnesses} onPick={(harness) => set({ harness })} />
        {!old && (
          <>
            <Select label="Profile" value={filter.profile} options={[['', 'All'], ...profiles.map((name): [string, string] => [name, name])]} onPick={(profile) => set({ profile })} />
            <SourceFilter all={sources} chosen={filter.sources} choose={(next) => set({ sources: next })} />
            <Select label="Size ≥" value={String(filter.minMb)} options={[['0', 'Any'], ['10', '10 MB'], ['50', '50 MB'], ['100', '100 MB']]} onPick={(v) => set({ minMb: Number(v) })} />
            <Select label="Idle ≥" value={String(filter.idleDays)} options={[['0', 'Any'], ['7', '1 week'], ['30', '1 month']]} onPick={(v) => set({ idleDays: Number(v) })} />
            <Select label="State" value={filter.state} options={[['', 'Any'], ['idle', 'Idle'], ['recent', 'Recent'], ['unreadable', 'Unreadable']]} onPick={(state) => set({ state })} />
          </>
        )}
        <label class="srch stsearch">
          <Icon name="search" />
          <input type="search" placeholder="Search sessions" aria-label="Search sessions" value={filter.search} onInput={(e) => set({ search: e.currentTarget.value })} />
        </label>
      </div>}
      {problem.value && (
        <div class="msg err stx" role="alert">
          <Icon name="warn" />
          <span class="tx">{problem.value}</span>
        </div>
      )}
      {warnings.length > 0 && (
        <div class="msg inf stx" role="status" title={warnings.join('\n')}>
          <Icon name="info" />
          <span class="tx">{warnings[0]}{warnings.length > 1 ? ` (and ${warnings.length - 1} more)` : ''}</span>
        </div>
      )}
      {held ? <Quarantine /> : old ? <Archived filter={filter} orca={orca} /> : <Live filter={filter} orca={orca} />}
      <div class="bar stbar">
        {!old && !held && (
          <>
            <span class="cnt">Selected: {chosen.length} sessions, {size(chosen.reduce((sum, r) => sum + r.bytes, 0))}{hidden > 0 && ` (${hidden} hidden by the filter)`}</span>
            <LiveActions>
              <button type="button" class="btn" aria-pressed={includeRecent.value} onClick={toggleInclude}>
                <Icon name="plusc" />
                Include anyway
              </button>
              <StorageMore ticked={chosen} />
            </LiveActions>
          </>
        )}
        {old && <ArchivedActions />}
        <div class="seg" role="group" aria-label="Sessions shown">
          <button type="button" aria-pressed={!old && !held} onClick={() => show('live')}>
            Live
          </button>
          <button type="button" aria-pressed={old} onClick={() => show('archived')}>
            Archived
          </button>
          <button type="button" aria-pressed={held} onClick={() => show('quarantine')}>
            Quarantine
          </button>
        </div>
      </div>
      <div class="ss" role="status">
        <span class="sst">
          {held ? '' : scanning.value ? `Scanning…${at ? ` ${at.done} of ${at.total}` : ''}`
            : old ? (archived.value ? `${archived.value.rows.length} archived sessions` : '')
            : view ? `${shown} sessions shown · ${view.sessions.length} in total${chosen.length ? ` · ${tickedText(chosen.length, hidden)}` : ''}` : ''}
          {notice.value && ` · ${notice.value}`}
        </span>
      </div>
      <ActionDialogs />
      <StorageRowMenu />
    </>
  );
}
