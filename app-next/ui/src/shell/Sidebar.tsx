// Profiles of every harness with run dot and quota, then the pages. Collapses to a 44 px rail. A right click on a
// profile opens its menu, with Launch / Switch to first: the one place outside the header that has it (D12).
import { signal } from '@preact/signals';
import type { ProfileQuota, QuotaWindow } from '../bridge';
import { PointerMenu, type MenuEntry } from '../components/Menu';
import { addAccount } from '../dialogs/profile/store';
import { Icon, type IconName } from '../components/Icon';
import { AgyAddDialog, agyAdding } from '../pages/chats/harness/AgyAccount';
import { CodexAddDialog, codexAdding } from '../pages/chats/harness/CodexAccount';
import { launchHarness } from '../pages/chats/harness/profiles';
import { drive, needsAction } from '../pages/drive/store';
import { canLaunch } from '../pages/chats/harness/agyMenu';
import { busy, launch } from '../pages/profile/actions';
import { profileMenu } from '../pages/profile/ProfileHeader';
import { harnesses, page, profiles, rail, reading, selected, type Page, type ShellProfile } from './store';
import { barLabel, barLevel, percent } from './quota';
import { clock } from './time';
import { queue, queueOpen } from './queue';
import { active, waitingFor } from './queuePlan';

const icons: Record<ShellProfile['harness'], IconName> = { claude: 'claude', codex: 'codex', agy: 'layers' };

const used = (w: QuotaWindow | null) => w?.usedPercent ?? null;
const quotaLine = (q: ProfileQuota) => `5h ${percent(used(q.fiveHour))} · wk ${percent(used(q.sevenDay))}`;
// a stale reading says its age beside the name, where it fits in 220 px
const asOf = (q: ProfileQuota | null) => (q?.stale && q.capturedAt ? `as of ${clock(new Date(q.capturedAt))}` : '');
// Codex records when its 5-hour window starts again; the same place beside the name (sc07)
const resets = (q: ProfileQuota | null) => (q?.harness === 'codex' && !q.stale && q.fiveHour?.resetsAt ? `resets ${clock(new Date(q.fiveHour.resetsAt))}` : '');
// "Default" -> D, "Account 2" -> A2
const initials = (name: string) => name.split(/\s+/).map((w) => (/^\d+$/.test(w) ? w : w[0]?.toUpperCase())).join('').slice(0, 3);

const title = (harness: string, p: ShellProfile) =>
  [harness, p.name, p.account, p.signedIn === false && 'not signed in yet', p.quota && quotaLine(p.quota), asOf(p.quota), resets(p.quota), p.quota?.note].filter(Boolean).join(' · ');

const isOn = (p: ShellProfile) => page.value === 'chats' && selected.value === p.key;

function choose(p: ShellProfile) {
  selected.value = p.key;
  page.value = 'chats';
}

const allKey = (h: ShellProfile['harness']) => `${h}|*`;
const allOn = (h: ShellProfile['harness']) => page.value === 'chats' && selected.value === allKey(h);

function chooseAll(h: ShellProfile['harness']) {
  selected.value = allKey(h);
  page.value = 'chats';
}

const menuAt = signal<{ key: string; x: number; y: number } | null>(null);

// the context-menu key and Shift+F10 come as the same event, some without a pointer: then at the row
function openMenu(e: MouseEvent, p: ShellProfile) {
  e.preventDefault();
  const row = (e.currentTarget as HTMLElement).getBoundingClientRect();
  menuAt.value = e.clientX || e.clientY ? { key: p.key, x: e.clientX, y: e.clientY } : { key: p.key, x: row.left + 24, y: row.bottom };
}

function ProfileMenu() {
  const at = menuAt.value;
  const p = at && profiles.value.find((x) => x.key === at.key);
  if (!at || !p) return null;
  const start: MenuEntry = {
    label: p.running ? 'Switch to' : 'Launch',
    icon: p.running ? 'swap' : 'play',
    disabled: busy.value[p.key],
    onSelect: () => void (p.harness === 'claude' ? launch(p) : launchHarness(p)),
  };
  const more = profileMenu(p);
  const entries: MenuEntry[] = !canLaunch(p) ? more : more.length ? [start, 'separator', ...more] : [start];
  // the agy CLI has nothing to offer: no empty menu
  return entries.length === 0 ? null : <PointerMenu key={p.key} x={at.x} y={at.y} label={`Actions of ${p.name}`} entries={entries} onClose={() => (menuAt.value = null)} />;
}

function Bar({ window, value }: { window: '5h' | 'wk'; value: number | null }) {
  return (
    <span class={barLevel(value)}>
      {value !== null && <i style={{ width: `${Math.min(100, Math.max(0, value))}%` }} />}
      <b>{barLabel(window, value)}</b>
    </span>
  );
}

// UI-43: how many actions wait for this profile to close
const queued = (p: ShellProfile) => waitingFor(queue.value, p.harness, p.id);

function WaitingButton({ collapsed }: { collapsed?: boolean }) {
  const n = queue.value.filter(active).length;
  if (!queue.value.length) return null;
  const label = `Waiting (${n})`;
  return (
    <button type="button" class={collapsed ? 'ib' : 'nv'} aria-label={collapsed ? label : undefined} title={label} onClick={() => (queueOpen.value = true)}>
      <Icon name="clock" />
      {!collapsed && <span>{label}</span>}
    </button>
  );
}

function ProfileRow({ harness, p }: { harness: string; p: ShellProfile }) {
  const busyBars = reading.value.has(p.key);
  return (
    <button type="button" data-profile={p.harness === 'claude' ? p.id : undefined} class={`pr${isOn(p) ? ' on' : ''}${p.quota?.stale ? ' stale' : ''}${busyBars ? ' reading' : ''}`} aria-busy={busyBars || undefined} aria-current={isOn(p) ? 'page' : undefined} title={title(harness, p)} onClick={() => choose(p)} onContextMenu={(e) => openMenu(e, p)}>
      <span class={`dot${p.running ? ' run' : ''}`} aria-hidden="true" />
      <span class="nm">
        <span>
          {p.name}
          <span class="sr">, {p.running ? 'running' : 'idle'}</span>
        </span>
        {(asOf(p.quota) || resets(p.quota)) && <span class="rs">{asOf(p.quota) || resets(p.quota)}</span>}
        {queued(p) > 0 && <span class="rs">Waiting ({queued(p)})</span>}
      </span>
      {p.account && <span class="ac">{p.account}</span>}
      {p.quota && (
        <span class="qb">
          <Bar window="5h" value={used(p.quota.fiveHour)} />
          <Bar window="wk" value={used(p.quota.sevenDay)} />
        </span>
      )}
    </button>
  );
}

const pages: { id: Page; label: string; icon: IconName }[] = [
  { id: 'drive', label: 'Drive', icon: 'drive' },
  { id: 'storage', label: 'Storage', icon: 'storage' },
  { id: 'orca', label: 'Orca', icon: 'term' },
];

/** Chats on Drive that wait for this machine; none while Drive has not been read. */
const waiting = (id: Page) => (id === 'drive' ? drive.value?.rows.filter(needsAction).length ?? 0 : 0);

function NavButton({ id, label, icon }: { id: Page; label: string; icon: IconName }) {
  const on = page.value === id;
  return (
    <button type="button" class={`nv${on ? ' on' : ''}`} aria-current={on ? 'page' : undefined} onClick={() => (page.value = id)}>
      <Icon name={icon} />
      <span>{label}</span>
      {waiting(id) > 0 && (
        <span class="badge" style={{ marginLeft: 'auto' }}>
          {waiting(id)}
          <span class="sr"> need action</span>
        </span>
      )}
    </button>
  );
}

function RailButton({ id, label, icon }: { id: Page; label: string; icon: IconName }) {
  const name = waiting(id) ? `${label}, ${waiting(id)} need action` : label;
  return (
    <button type="button" class="ib" aria-label={name} title={name} aria-current={page.value === id ? 'page' : undefined} onClick={() => (page.value = id)}>
      <Icon name={icon} />
    </button>
  );
}

function toggleRail() {
  rail.value = !rail.value;
  // the other layout is a new button: keep the keyboard on the toggle
  requestAnimationFrame(() => document.querySelector<HTMLElement>('[data-rail]')?.focus());
}

function Toggle({ label, icon }: { label: string; icon: IconName }) {
  return (
    <button type="button" class="ib" data-rail aria-label={label} title={label} onClick={toggleRail}>
      <Icon name={icon} />
    </button>
  );
}

function Rail() {
  return (
    <nav class="side rl" aria-label="Profiles and pages">
      <Toggle label="Expand sidebar" icon="dblR" />
      {harnesses.filter((h) => profiles.value.some((p) => p.harness === h.id)).map((h) => (
        <>
          <span class="rsep" aria-hidden="true" />
          <button type="button" class={`rp${allOn(h.id) ? ' on' : ''}`} aria-label={`${h.label} · All chats`} title={`${h.label} · All chats`} onClick={() => chooseAll(h.id)}>
            All
          </button>
          {profiles.value.filter((p) => p.harness === h.id).map((p) => (
            <button key={p.key} type="button" data-profile={p.harness === 'claude' ? p.id : undefined} class={`rp${isOn(p) ? ' on' : ''}`} aria-label={`${h.label} · ${p.name}, ${p.running ? 'running' : 'idle'}${queued(p) ? `, ${queued(p)} waiting` : ''}`} title={title(h.label, p)} onClick={() => choose(p)} onContextMenu={(e) => openMenu(e, p)}>
              {initials(p.name)}
              <span class={`dot${p.running ? ' run' : ''}`} aria-hidden="true" />
            </button>
          ))}
        </>
      ))}
      <span class="rsep" aria-hidden="true" />
      {pages.map((p) => <RailButton {...p} />)}
      <WaitingButton collapsed />
      <div class="grow" />
      <RailButton id="settings" label="Settings" icon="gear" />
    </nav>
  );
}

// the add-account dialogs of the other harnesses are here because their menu entries work from any page
export function Sidebar() {
  return (
    <>
      {rail.value ? <Rail /> : <Full />}
      <ProfileMenu />
      {codexAdding.value && <CodexAddDialog />}
      {agyAdding.value && <AgyAddDialog />}
    </>
  );
}

function Full() {
  return (
    <nav class="side" aria-label="Profiles and pages">
      <div class="side-top">
        <Toggle label="Collapse sidebar" icon="dblL" />
      </div>
      {harnesses.map((h) => {
        const list = profiles.value.filter((p) => p.harness === h.id);
        return (
          <>
            <div class="sec">
              <Icon name={icons[h.id]} />
              {h.label}
            </div>
            {list.length > 0 && (
              <button type="button" data-all={h.id} class={`pr${allOn(h.id) ? ' on' : ''}`} aria-current={allOn(h.id) ? 'page' : undefined} title={`${h.label} · every chat of every profile`} onClick={() => chooseAll(h.id)}>
                <span class="dot all" aria-hidden="true" />
                <span class="nm">All</span>
              </button>
            )}
            {list.map((p) => <ProfileRow key={p.key} harness={h.label} p={p} />)}
            {h.id !== 'claude' && !list.length && <span class="none">Not found on this computer</span>}
            {h.id === 'claude' && (
              <button type="button" class="add" onClick={addAccount}>
                <Icon name="plus" />
                Add account
              </button>
            )}
          </>
        );
      })}
      <div class="hr" />
      {pages.map((p) => <NavButton {...p} />)}
      <WaitingButton />
      <div class="grow" />
      <div class="hr" />
      <NavButton id="settings" label="Settings" icon="gear" />
    </nav>
  );
}
