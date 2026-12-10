// The header of a profile page: name, Launch / Switch to, and the ⋯ menu (sc01). Launch and Switch to are only here (D12).
import { useEffect } from 'preact/hooks';
import { Icon } from '../../components/Icon';
import { MenuButton, type MenuEntry } from '../../components/Menu';
import { openMissing } from '../../dialogs/missing/store';
import { addAccount, addShortcuts, deleteProfile, renameProfile } from '../../dialogs/profile/store';
import { startUpdatePoll, stopStuck, stuck } from '../../shell/notices/profileNotices';
import { harnesses, type ShellProfile } from '../../shell/store';
import { busy, launch, openFolder, quit, restart } from './actions';

const later = 'Available in a later version';

function profileMenu(p: ShellProfile): MenuEntry[] {
  const claude = p.harness === 'claude';
  const doing = busy.value[p.key];
  const needsRunning = !claude ? later : doing ?? (p.running ? undefined : 'The profile is not running');
  return [
    { label: 'Add account', icon: 'plus', keys: 'Ctrl+N', disabled: claude ? undefined : later, onSelect: addAccount },
    ...(claude ? [{ label: 'Rename…', icon: 'pencil', keys: 'F2', onSelect: () => renameProfile(p) } as const] : []),
    { label: 'Add shortcuts', icon: 'shortcut', disabled: claude ? undefined : later, onSelect: () => void addShortcuts(p) },
    ...(claude ? [{ label: 'Open folder', icon: 'folder', onSelect: () => openFolder(p) } as const] : []),
    'separator',
    { label: 'Quit', icon: 'x', disabled: needsRunning, onSelect: () => void quit(p) },
    { label: 'Restart', icon: 'refresh', disabled: needsRunning, onSelect: () => void restart(p) },
    'separator',
    { label: 'Why is a chat missing?', icon: 'search', disabled: claude ? undefined : later, onSelect: () => openMissing(p) },
    { label: 'Stop stuck processes', icon: 'stop', disabled: stuck.value.has(p.id) ? undefined : 'No stuck process was found', onSelect: () => void stopStuck(p) },
    ...(claude ? ['separator' as const, { label: 'Delete…', icon: 'trash', keys: 'Del', disabled: p.isOriginal ? 'The original profile cannot be deleted' : undefined, onSelect: () => deleteProfile(p) } as const] : []),
  ];
}

export function ProfileHeader({ profile }: { profile: ShellProfile }) {
  useEffect(startUpdatePoll, []);
  const claude = profile.harness === 'claude';
  const doing = busy.value[profile.key];
  const label = harnesses.find((h) => h.id === profile.harness)!.label;
  const meta = [label, profile.running ? 'running' : 'idle', profile.isOriginal && 'your original'].filter(Boolean).join(' · ');
  return (
    <div class="ph">
      <div class="tl">
        <h1>{profile.name}</h1>
        <div class="meta" role="status">{doing ? `${meta} · ${doing}` : meta}</div>
      </div>
      <button
        type="button"
        class="btn"
        aria-disabled={!claude || doing ? true : undefined}
        title={claude ? doing : later}
        onClick={() => claude && !doing && void launch(profile)}
      >
        <Icon name={profile.running ? 'swap' : 'play'} />
        {profile.running ? 'Switch to' : 'Launch'}
      </button>
      <MenuButton key={profile.key} label="Profile actions" entries={profileMenu(profile)}>
        <Icon name="dots" />
      </MenuButton>
    </div>
  );
}
