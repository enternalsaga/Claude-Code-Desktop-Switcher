// UI-44: what was still waiting when SessionJanus last closed. Asked before anything runs. Not in the mockup.
import { Dialog } from '../components/Dialog';
import { ListView, Row } from '../components/ListView';
import { answerPending, pending, pendingOpen } from './queue';

const when = (iso: string) => new Date(iso).toLocaleString();

export function PendingQueueDialog() {
  if (!pendingOpen.value || pending.value.length === 0) return null;
  return (
    <Dialog
      title="Actions still waiting from last time"
      wide
      onClose={() => (pendingOpen.value = false)}
      summary="Nothing runs until you choose. Run waits for the profile to close if it is open."
      actions={
        <>
          <button type="button" class="btn" onClick={() => (pendingOpen.value = false)}>
            Decide later
          </button>
          <button type="button" class="btn" onClick={() => void answerPending('discard')}>
            Discard all
          </button>
          <button type="button" class="btn primary" onClick={() => void answerPending('resume')}>
            Run all
          </button>
        </>
      }
    >
      <ListView label="Saved actions" cols="minmax(0,1fr) minmax(0,1fr) 150px 140px" head={['Action', 'Waits for', 'Queued at', '']}>
        {pending.value.map((item) => {
          const names = item.profiles.map((p) => p.name).join(', ');
          return (
            <Row
              key={item.id}
              cells={[
                <span title={item.title}>{item.title}</span>,
                <span title={names}>{names}</span>,
                when(item.queuedAt),
                <span>
                  <button type="button" class="btn" onClick={() => void answerPending('resume', item.id)}>
                    Run
                  </button>{' '}
                  <button type="button" class="btn" onClick={() => void answerPending('discard', item.id)}>
                    Discard
                  </button>
                </span>,
              ]}
            />
          );
        })}
      </ListView>
    </Dialog>
  );
}
