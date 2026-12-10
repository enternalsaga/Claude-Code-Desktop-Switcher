// The strip above the page; there only while there is a notice.
import { Icon } from '../components/Icon';
import { notices } from './store';

export function Notices() {
  return (
    <>
      {notices.value.map((n) => (
        <div key={n.id} class={`nt ${n.kind}`} role="status">
          <Icon name={n.kind === 'ok' ? 'check' : n.kind} />
          <span class="tx">{n.text}</span>
          {n.action && (
            <button type="button" class="btn" onClick={n.action.run}>
              {n.action.label}
            </button>
          )}
          {n.dismiss && (
            <button type="button" class="ib" aria-label="Dismiss" title="Dismiss" onClick={n.dismiss}>
              <Icon name="x" />
            </button>
          )}
        </div>
      ))}
    </>
  );
}
