// Profiles of every harness with run dot and quota, then the pages. Collapses to a 44 px rail.
import type { ProfileQuota, QuotaWindow } from '../bridge';
import { addAccount } from '../dialogs/profile/store';
import { Icon, type IconName } from '../components/Icon';
import { drive, needsAction } from '../pages/drive/store';
import { harnesses, page, profiles, rail, selected, type Page, type ShellProfile } from './store';
import { clock } from './time';

const icons: Record<ShellProfile['harness'], IconName> = { claude: 'claude', codex: 'codex', agy: 'layers' };

const used = (w: QuotaWindow | null) => w?.usedPercent ?? null;
const percent = (v: number | null) => (v === null ? '—' : `${Math.round(v)}%`);
const quotaLine = (q: ProfileQuota) => `5h ${percent(used(q.fiveHour))} · wk ${percent(used(q.sevenDay))}`;
// a stale reading says its age beside the name, where it fits in 220 px
const asOf = (q: ProfileQuota | null) => (q?.stale && q.capturedAt ? `as of ${clock(new Date(q.capturedAt))}` : '');
// Codex records when its 5-hour window starts again; the same place beside the name (sc07)
const resets = (q: ProfileQuota | null) => (q?.harness === 'codex' && !q.stale && q.fiveHour?.resetsAt ? `resets ${clock(new Date(q.fiveHour.resetsAt))}` : '');
// "Default" -> D, "Account 2" -> A2
const initials = (name: string) => name.split(/\s+/).map((w) => (/^\d+$/.test(w) ? w : w[0]?.toUpperCase())).join('').slice(0, 3);

const title = (harness: string, p: ShellProfile) =>
  [harness, p.name, p.quota && quotaLine(p.quota), asOf(p.quota), resets(p.quota), p.quota?.note].filter(Boolean).join(' · ');

const isOn = (p: ShellProfile) => page.value === 'chats' && selected.value === p.key;

function choose(p: ShellProfile) {
  selected.value = p.key;
  page.value = 'chats';
}

function Bar({ value }: { value: number | null }) {
  return value === null ? <span class="unk" /> : <span><i style={{ width: `${Math.min(100, Math.max(0, value))}%` }} /></span>;
}

function ProfileRow({ harness, p }: { harness: string; p: ShellProfile }) {
  return (
    <button type="button" data-profile={p.harness === 'claude' ? p.id : undefined} class={`pr${isOn(p) ? ' on' : ''}${p.quota?.stale ? ' stale' : ''}`} aria-current={isOn(p) ? 'page' : undefined} title={title(harness, p)} onClick={() => choose(p)}>
      <span class={`dot${p.running ? ' run' : ''}`} aria-hidden="true" />
      <span class="nm">
        <span>
          {p.name}
          <span class="sr">, {p.running ? 'running' : 'idle'}</span>
        </span>
        {(asOf(p.quota) || resets(p.quota)) && <span class="rs">{asOf(p.quota) || resets(p.quota)}</span>}
      </span>
      {p.quota && (
        <>
          <span class="q">{quotaLine(p.quota)}</span>
          <span class="qb" aria-hidden="true">
            <Bar value={used(p.quota.fiveHour)} />
            <Bar value={used(p.quota.sevenDay)} />
          </span>
        </>
      )}
    </button>
  );
}

const pages: { id: Page; label: string; icon: IconName }[] = [
  { id: 'drive', label: 'Drive', icon: 'drive' },
  { id: 'storage', label: 'Storage', icon: 'storage' },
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
          {profiles.value.filter((p) => p.harness === h.id).map((p) => (
            <button key={p.key} type="button" data-profile={p.harness === 'claude' ? p.id : undefined} class={`rp${isOn(p) ? ' on' : ''}`} aria-label={`${h.label} · ${p.name}, ${p.running ? 'running' : 'idle'}`} title={title(h.label, p)} onClick={() => choose(p)}>
              {initials(p.name)}
              <span class={`dot${p.running ? ' run' : ''}`} aria-hidden="true" />
            </button>
          ))}
        </>
      ))}
      <span class="rsep" aria-hidden="true" />
      {pages.map((p) => <RailButton {...p} />)}
      <div class="grow" />
      <RailButton id="settings" label="Settings" icon="gear" />
    </nav>
  );
}

export function Sidebar() {
  if (rail.value) return <Rail />;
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
      <div class="grow" />
      <div class="hr" />
      <NavButton id="settings" label="Settings" icon="gear" />
    </nav>
  );
}
