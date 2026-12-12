// UI-43: the host's queue of writes that wait for a profile to close. The host keeps it, so a reloaded page reads it again.
import { signal } from '@preact/signals';
import { BridgeFailure, call, on, type QueueAddRequest, type QueueEntry, type QueuePendingEntry, type QueueProfile } from '../bridge';
import { chatsId, refreshChats, stateOf } from '../pages/chats/store';
import { allId } from '../pages/chats/all';
import { active } from './queuePlan';
import { statusText } from './statusText';
import { hideNotice, type Notice, profiles, showNotice } from './store';

export const queue = signal<QueueEntry[]>([]);
export const queueOpen = signal(false);

export const profileName = (harness: string, id: string) =>
  profiles.value.find((p) => p.harness === harness && p.id.toLowerCase() === id.toLowerCase())?.name ?? id;

export const queueProfiles = (harness: string, ids: string[]): QueueProfile[] =>
  ids.map((id) => ({ harness, id, name: profileName(harness, id) }));

const noticeId = (item: QueueEntry) => `queue-${item.id}`;

export async function dismissEntry(id: string) {
  hideNotice(`queue-${id}`);
  await call('queue.cancel', { id });
}

/** UI-56: the button a finished item's notice has in place of Details; a lane that has one sets it. */
export const endedAction: { of: (item: QueueEntry) => Notice['action'] } = { of: () => undefined };

// what ran shows as a write by hand does: the lists that show those profiles read again, and a notice says what came of it
function ended(item: QueueEntry) {
  for (const { harness, id } of item.profiles) {
    const profile = profiles.value.find((p) => p.harness === harness && p.id === id);
    const lists = profile ? [chatsId(profile), allId(profile.harness)] : [];
    for (const list of lists) if (stateOf(list).data) void refreshChats(list, true);
  }
  showNotice({
    id: noticeId(item),
    kind: item.state === 'done' ? 'ok' : 'warn',
    text: `${item.title}: ${item.text}`,
    action: endedAction.of(item) ?? { label: 'Details', run: () => (queueOpen.value = true) },
    dismiss: () => void dismissEntry(item.id),
  });
}

function show(items: QueueEntry[]) {
  const was = new Map(queue.value.map((i) => [i.id, i.state]));
  queue.value = items;
  for (const item of items) if (!active(item) && was.get(item.id) !== item.state) ended(item);
}

on('queue.changed', (data) => show(data.items));

export async function readQueue() {
  show((await call('queue.list')).items);
}

// UI-44: what the last run left in the file. The host keeps the list, so a reloaded page asks again; nothing runs until answered.
export const pending = signal<QueuePendingEntry[]>([]);
export const pendingOpen = signal(false);

export async function readPending() {
  const view = await call('queue.pending');
  pending.value = view.items;
  pendingOpen.value = view.items.length > 0;
  if (view.note) showNotice({ id: 'queue-note', kind: 'warn', text: view.note, dismiss: () => hideNotice('queue-note') });
}

/** Run or Discard one saved item, or all of them when no id is given. */
export async function answerPending(action: 'resume' | 'discard', id?: string) {
  try {
    if (action === 'discard') await call('queue.discard', { id: id ?? null });
    else {
      const done = await call('queue.resume', { id: id ?? null });
      if (done.refused.length) showNotice({ id: 'queue', kind: 'warn', text: done.refused.join(' '), dismiss: () => hideNotice('queue') });
    }
  } catch (error) {
    showNotice({ id: 'queue', kind: 'warn', text: error instanceof BridgeFailure ? error.message : String(error), dismiss: () => hideNotice('queue') });
  }
  await readPending();
  await readQueue();
}

/** False when the host refused it; the notice says why. */
export async function runWhenClosed(request: Omit<QueueAddRequest, 'plan' | 'rename' | 'storage' | 'relocate'> & Partial<QueueAddRequest>) {
  try {
    await call('queue.add', { plan: null, rename: null, storage: null, relocate: null, ...request });
    hideNotice('queue');
    return true;
  } catch (error) {
    const text = error instanceof BridgeFailure ? (error.code === 'invalid' ? error.message : statusText(error.code, { message: error.message }).text) : String(error);
    showNotice({ id: 'queue', kind: 'warn', text, dismiss: () => hideNotice('queue') });
    return false;
  }
}
