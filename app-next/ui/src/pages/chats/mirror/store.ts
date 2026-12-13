// The pinned chats of the live mirror (at most five), and what the row menu does with them.
import { signal } from '@preact/signals';
import { useEffect } from 'preact/hooks';
import { call, type MirrorChatState, type MirrorPinned, type MirrorResult } from '../../../bridge';
import { failureText, tell } from '../../../dialogs/profile/store';
import { harnesses, hideNotice, profiles, showNotice, type Harness, type ShellProfile } from '../../../shell/store';
import { launch } from '../../profile/actions';
import { canLaunch } from '../harness/agyMenu';
import { launchHarness } from '../harness/profiles';

export const pins = signal<MirrorPinned[]>([]);

export interface RowMenu {
  x: number;
  y: number;
  harness: Harness;
  profileId: string;
  chatId: string;
  title: string;
  state: MirrorChatState;
}

export const rowMenu = signal<RowMenu | null>(null);

/** The chats state of another harness than Claude is keyed "codex|work". */
export function ownerOf(listId: string): { harness: Harness; profileId: string } {
  const at = listId.indexOf('|');
  return at < 0 ? { harness: 'claude', profileId: listId } : { harness: listId.slice(0, at) as Harness, profileId: listId.slice(at + 1) };
}

/** The Mirror column of a list: null when none of its chats is pinned, and the column is then left out. */
export function mirrorMarks(listId: string, chatIds: readonly { id: string }[]): Map<string, string> | null {
  const { harness } = ownerOf(listId);
  const mine = new Map(pins.value.filter((p) => p.harness === harness).map((p) => [p.chatId, p.text]));
  return chatIds.some((c) => mine.has(c.id)) ? mine : null;
}

export async function refreshPins() {
  try {
    pins.value = (await call('mirror.status')).pins;
  } catch (error) {
    tell('mirror', 'warn', failureText(error));
  }
}

/** Read when a list shows, and while something is pinned every few seconds: the mirror writes on its own. */
export function useMirrorPins() {
  useEffect(() => {
    void refreshPins();
    const timer = setInterval(() => pins.value.length && void refreshPins(), 3000);
    return () => {
      clearInterval(timer);
      rowMenu.value = null;
    };
  }, []);
}

export async function openRowMenu(e: MouseEvent, listId: string, chat: { id: string; title: string }) {
  e.preventDefault();
  const row = (e.currentTarget as HTMLElement).getBoundingClientRect();
  // the Menu key sends no pointer position
  const [x, y] = e.clientX || e.clientY ? [e.clientX, e.clientY] : [row.left + 40, row.bottom];
  const { harness, profileId } = ownerOf(listId);
  try {
    const state = await call('mirror.chat', { harness, profileId, chatId: chat.id });
    rowMenu.value = { x, y, harness, profileId, chatId: chat.id, title: chat.title, state };
  } catch (error) {
    tell('mirror', 'warn', failureText(error));
  }
}

async function change(run: () => Promise<MirrorResult>) {
  hideNotice('mirror');
  try {
    const result = await run();
    if (result.status !== 'done') tell('mirror', 'warn', result.reason ?? 'Could not change the mirror.');
  } catch (error) {
    tell('mirror', 'warn', failureText(error));
  }
  await refreshPins();
}

export const togglePin = (m: RowMenu) =>
  change(() => (m.state.pinned
    ? call('mirror.unpin', { harness: m.harness, chatId: m.chatId })
    : call('mirror.pin', { harness: m.harness, profileId: m.profileId, chatId: m.chatId })));

export const setCodexSync = (m: RowMenu, codexProfileId: string | null) => change(() => call('mirror.codexSync', { chatId: m.chatId, codexProfileId }));

export const openMirrorFile = (m: RowMenu) => change(() => call('mirror.open', { harness: m.harness, chatId: m.chatId }));

export const reflectTargets = (source: Harness) => profiles.value.filter((p) => p.harness !== source);

export const targetName = (p: ShellProfile) => `${harnesses.find((h) => h.id === p.harness)!.label} / ${p.name}`;

export async function reflect(m: RowMenu, target: ShellProfile) {
  hideNotice('mirror');
  try {
    const r = await call('mirror.reflect', { harness: m.harness, chatId: m.chatId, targetHarness: target.harness, targetProfileId: target.id });
    if (r.status !== 'done') return tell('mirror', 'warn', r.reason ?? 'Could not reflect the chat.');
    if (r.mode === 'clipboard') {
      await navigator.clipboard.writeText(r.prompt!);
      // the agy CLI has no window to open: the prompt on the clipboard is the whole step
      if (canLaunch(target)) await (target.harness === 'claude' ? launch(target) : launchHarness(target));
    }
    showNotice({ id: 'mirror', kind: 'info', needsAction: r.mode === 'clipboard', dismiss: () => hideNotice('mirror'),
      text: r.mode === 'clipboard'
        ? `Reflected to ${targetName(target)}. The prompt is on the clipboard: paste it into a new chat there.`
        : `Reflected to ${targetName(target)}.` });
  } catch (error) {
    tell('mirror', 'warn', failureText(error));
  }
}
