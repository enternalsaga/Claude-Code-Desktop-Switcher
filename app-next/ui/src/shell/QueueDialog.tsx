// UI-43: what waits for a profile to close, and what came of what ran. Not in the mockup.
import { Dialog } from '../components/Dialog';
import { ListView, Row } from '../components/ListView';
import { reasonText } from '../pages/chats/actions/reasons';
import type { QueueEntry } from '../bridge';
import { dismissEntry, queue, queueOpen } from './queue';

const stateName: Record<string, string> = { waiting: 'Waiting', running: 'Running…', done: 'Done', failed: 'Not applied' };

// why rows of an item were left out, once each
function why(item: QueueEntry) {
  const reasons = [
    ...(item.plan?.rows ?? []).filter((r) => r.status !== 'done' && r.status !== 'superseded').map((r) => reasonText(r.reason)),
    ...(item.rename?.rows ?? []).filter((r) => r.status !== 'done').map((r) => reasonText(r.reason)),
    ...(item.relocate?.rows ?? []).filter((r) => r.status !== 'done').map((r) => reasonText(r.reason)),
    ...(item.storage?.results ?? []).filter((r) => r.status !== 'done').map((r) => `${r.title}: ${r.reason}`),
  ];
  return [item.text, ...new Set(reasons.filter(Boolean))].filter(Boolean).join(' · ');
}

export function QueueDialog() {
  if (!queueOpen.value) return null;
  const close = () => (queueOpen.value = false);
  return (
    <Dialog
      title="Waiting for a profile to close"
      wide
      onClose={close}
      actions={
        <button type="button" class="btn" onClick={close}>
          Close
        </button>
      }
    >
      {queue.value.length ? (
        <ListView label="Waiting actions" cols="minmax(0,1fr) 110px minmax(0,1fr) 90px" head={['Action', 'State', 'Waits for / result', '']}>
          {queue.value.map((item) => {
            const detail = item.state === 'waiting' ? item.profiles.map((p) => p.name).join(', ') : why(item);
            return (
              <Row
                key={item.id}
                cells={[
                  <span title={item.title}>{item.title}</span>,
                  stateName[item.state] ?? item.state,
                  <span title={detail}>{detail}</span>,
                  <button type="button" class="btn" onClick={() => void dismissEntry(item.id)}>
                    {item.state === 'waiting' ? 'Cancel' : item.state === 'running' ? 'Stop' : 'Dismiss'}
                  </button>,
                ]}
              />
            );
          })}
        </ListView>
      ) : (
        <p>Nothing is waiting.</p>
      )}
    </Dialog>
  );
}
