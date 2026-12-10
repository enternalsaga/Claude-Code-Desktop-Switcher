// The frame of each page. Their content arrives with the lanes that own ui\src\pages.
import type { ComponentChildren } from 'preact';
import { Icon } from '../components/Icon';
import { MenuButton, type MenuEntry } from '../components/Menu';
import { openMissing } from '../dialogs/missing/store';
import { harnesses, loadedAt, loading, profiles, refresh, selected, type Page, type ShellProfile } from './store';
import { clock } from './time';

const later = 'Available in a later version';

function Frame({ title, meta, actions, children }: { title: string; meta?: string; actions?: ComponentChildren; children: ComponentChildren }) {
  return (
    <>
      <div class="ph">
        <div class="tl">
          <h1>{title}</h1>
          {meta && <div class="meta">{meta}</div>}
        </div>
        {actions}
      </div>
      {children}
    </>
  );
}

function Empty({ id, text }: { id?: string; text: string }) {
  return (
    <div class="lv" id={id}>
      <div class="emp">{text}</div>
    </div>
  );
}

const profileMenu = (p: ShellProfile): MenuEntry[] => {
  const claude = p.harness === 'claude';
  return [
    { label: 'Add account', icon: 'plus', keys: 'Ctrl+N', disabled: later },
    ...(claude ? [{ label: 'Rename…', icon: 'pencil', keys: 'F2', disabled: later } as const] : []),
    { label: 'Add shortcuts', icon: 'shortcut', disabled: later },
    ...(claude ? [{ label: 'Open folder', icon: 'folder', disabled: later } as const] : []),
    'separator',
    { label: 'Why is a chat missing?', icon: 'search', disabled: claude ? undefined : later, onSelect: () => openMissing(p) },
    { label: 'Stop stuck processes', icon: 'stop', disabled: later },
    ...(claude ? ['separator' as const, { label: 'Delete…', icon: 'trash', keys: 'Del', disabled: later } as const] : []),
  ];
};

function RefreshControl() {
  const at = loadedAt.value;
  return (
    <div class="tool">
      <span class="ld" role="status">
        {loading.value ? 'Loading…' : at ? `Loaded ${clock(at)}` : ''}
      </span>
      <button type="button" class="ib bd" aria-label="Refresh (F5)" title="Refresh (F5)" onClick={() => void refresh()}>
        <Icon name="refresh" />
      </button>
    </div>
  );
}

function ChatsPage() {
  const p = profiles.value.find((x) => x.key === selected.value) ?? profiles.value[0];
  if (!p) {
    return (
      <Frame title="Profiles">
        <RefreshControl />
        <Empty id="chats" text={loading.value ? 'Reading profiles…' : 'No profile found.'} />
      </Frame>
    );
  }
  const label = harnesses.find((h) => h.id === p.harness)!.label;
  const meta = [label, p.running ? 'running' : 'idle', p.isOriginal && 'your original'].filter(Boolean).join(' · ');
  return (
    <Frame
      title={p.name}
      meta={meta}
      actions={
        <>
          <button type="button" class="btn" aria-disabled="true" title={later}>
            <Icon name={p.running ? 'swap' : 'play'} />
            {p.running ? 'Switch to' : 'Launch'}
          </button>
          <MenuButton key={p.key} label="Profile actions" entries={profileMenu(p)}>
            <Icon name="dots" />
          </MenuButton>
        </>
      }
    >
      <RefreshControl />
      <Empty id="chats" text="The chat list comes in a later version." />
      <div class="ss" />
    </Frame>
  );
}

const placeholders: Record<Exclude<Page, 'chats'>, string> = { drive: 'Drive', storage: 'Storage', settings: 'Settings' };

export function CurrentPage({ id }: { id: Page }) {
  if (id === 'chats') return <ChatsPage />;
  return (
    <Frame title={placeholders[id]}>
      <Empty text={`${placeholders[id]} comes in a later version.`} />
    </Frame>
  );
}
