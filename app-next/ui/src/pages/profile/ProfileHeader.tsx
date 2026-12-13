// The header of a profile page: name, Launch / Switch to, and the ⋯ menu (sc01). Launch and Switch to are only here (D12).
import { useEffect } from 'preact/hooks';
import { Icon, type IconName } from '../../components/Icon';
import { MenuButton, type MenuEntry } from '../../components/Menu';
import { openMissing } from '../../dialogs/missing/store';
import { addAccount, addShortcuts, deleteProfile, renameProfile } from '../../dialogs/profile/store';
import { startUpdatePoll, stopStuck, stuck } from '../../shell/notices/profileNotices';
import { harnesses, reading, refreshQuota, type ShellProfile } from '../../shell/store';
import { addAgyShortcuts, agyAdding } from '../chats/harness/AgyAccount';
import { agyMenu, canLaunch, type AgyEntry } from '../chats/harness/agyMenu';
import { addCodexShortcuts, codexAdding } from '../chats/harness/CodexAccount';
import { launchHarness } from '../chats/harness/profiles';
import { busy, launch, openFolder, quit, restart } from './actions';

const missing = (p: ShellProfile): MenuEntry => ({ label: 'Why is a chat missing?', icon: 'search', onSelect: () => openMissing(p) });

const quotaEntry = (p: ShellProfile): MenuEntry => ({ label: 'Refresh quota', icon: 'refresh', disabled: reading.value.has(p.key) ? 'Reading the quota' : undefined, onSelect: () => void refreshQuota(p) });

// as agyMenu.ts says, with what each entry does
const agyEntry = (p: ShellProfile, e: AgyEntry): MenuEntry => {
  if (e.id === 'quota') return quotaEntry(p);
  const does: Record<Exclude<AgyEntry['id'], 'quota'>, { icon: IconName; keys?: string; onSelect: () => void }> = {
    add: { icon: 'plus', onSelect: () => (agyAdding.value = true) },
    rename: { icon: 'pencil', keys: 'F2', onSelect: () => renameProfile(p) },
    shortcuts: { icon: 'shortcut', onSelect: () => void addAgyShortcuts(p) },
    delete: { icon: 'trash', keys: 'Del', onSelect: () => deleteProfile(p) },
  };
  return { label: e.label, disabled: e.disabled, ...does[e.id] };
};

// only what the harness has
export function profileMenu(p: ShellProfile): MenuEntry[] {
  if (p.harness === 'codex')
    return [
      { label: 'Add account', icon: 'plus', onSelect: () => (codexAdding.value = true) },
      { label: 'Rename…', icon: 'pencil', keys: 'F2', onSelect: () => renameProfile(p) },
      { label: 'Add shortcuts', icon: 'shortcut', onSelect: () => void addCodexShortcuts(p) },
      quotaEntry(p),
      'separator',
      missing(p),
    ];
  if (p.harness === 'agy') return agyMenu(p).map((e) => agyEntry(p, e));
  const doing = busy.value[p.key];
  const needsRunning = doing ?? (p.running ? undefined : 'The profile is not running');
  return [
    { label: 'Add account', icon: 'plus', keys: 'Ctrl+N', onSelect: addAccount },
    { label: 'Rename…', icon: 'pencil', keys: 'F2', onSelect: () => renameProfile(p) },
    { label: 'Add shortcuts', icon: 'shortcut', onSelect: () => void addShortcuts(p) },
    { label: 'Open folder', icon: 'folder', onSelect: () => openFolder(p) },
    quotaEntry(p),
    'separator',
    { label: 'Quit', icon: 'x', disabled: needsRunning, onSelect: () => void quit(p) },
    { label: 'Restart', icon: 'refresh', disabled: needsRunning, onSelect: () => void restart(p) },
    'separator',
    missing(p),
    { label: 'Stop stuck processes', icon: 'stop', disabled: stuck.value.has(p.id) ? undefined : 'No stuck process was found', onSelect: () => void stopStuck(p) },
    'separator',
    { label: 'Delete…', icon: 'trash', keys: 'Del', disabled: p.isOriginal ? 'The original profile cannot be deleted' : undefined, onSelect: () => deleteProfile(p) },
  ];
}

export function ProfileHeader({ profile }: { profile: ShellProfile }) {
  useEffect(startUpdatePoll, []);
  const claude = profile.harness === 'claude';
  const doing = busy.value[profile.key];
  const menu = profileMenu(profile);
  const label = harnesses.find((h) => h.id === profile.harness)!.label;
  const meta = [label, profile.running ? 'running' : 'idle', profile.isOriginal && 'your original', profile.signedIn === false && 'not signed in yet', profile.account].filter(Boolean).join(' · ');
  return (
    <div class="ph">
      <div class="tl">
        <h1>{profile.name}</h1>
        <div class="meta" role="status">{doing ? `${meta} · ${doing}` : meta}</div>
      </div>
      {canLaunch(profile) && (
        <button
          type="button"
          class="btn"
          aria-disabled={doing ? true : undefined}
          title={doing}
          onClick={() => !doing && void (claude ? launch(profile) : launchHarness(profile))}
        >
          <Icon name={profile.running ? 'swap' : 'play'} />
          {profile.running ? 'Switch to' : 'Launch'}
        </button>
      )}
      {menu.length > 0 && (
        <MenuButton key={profile.key} label="Profile actions" entries={menu}>
          <Icon name="dots" />
        </MenuButton>
      )}
    </div>
  );
}
