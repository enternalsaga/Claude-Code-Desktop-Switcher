// Moving the old switcher's shortcuts and claude:// handler to the installed app: the list first, then the move.
import { useEffect, useState } from 'preact/hooks';
import { call, type CutoverResult } from '../../bridge';
import { Dialog } from '../../components/Dialog';
import { ListView, Row } from '../../components/ListView';
import { Refusal } from '../profile/ProfileDialogs';
import { failureText } from '../profile/store';

export const CutoverAction = ({ open }: { open: () => void }) => {
  const [blocked, setBlocked] = useState<string | null>(null);
  const [failed, setFailed] = useState('');
  const [ready, setReady] = useState(false);
  useEffect(
    () =>
      void call('cutover.plan').then(
        (r) => {
          setBlocked(r.blocked ?? null);
          setReady(true);
        },
        (e) => setFailed(failureText(e)),
      ),
    [],
  );
  return (
    <div class="cut">
      <button type="button" class="btn" disabled={!ready || blocked !== null} onClick={open}>
        Move shortcuts and sign-in links to Session Manager
      </button>
      {(blocked ?? failed) && <div class="mut">{blocked ?? failed}</div>}
    </div>
  );
};

const kinds: Record<string, string> = { shortcut: 'Shortcut', startup: 'Start with Windows', links: 'Sign-in links' };
const fileName = (path: string) => path.slice(path.lastIndexOf('\\') + 1);

export function CutoverDialog({ onClose }: { onClose: () => void }) {
  const [result, setResult] = useState<CutoverResult | null>(null);
  const [moved, setMoved] = useState(false);
  const [busy, setBusy] = useState(false);
  const [failed, setFailed] = useState<{ text: string; retry: () => void } | null>(null);

  const run = async (method: 'cutover.plan' | 'cutover.apply') => {
    setFailed(null);
    setBusy(true);
    try {
      setResult(await call(method));
      if (method === 'cutover.apply') setMoved(true);
    } catch (e) {
      setFailed({ text: failureText(e), retry: () => void run(method) });
    }
    setBusy(false);
  };
  useEffect(() => void run('cutover.plan'), []);

  const moves = result?.rows.filter((r) => r.status === 'move').length ?? 0;
  return (
    <Dialog
      wide
      title="Move shortcuts and sign-in links to Session Manager"
      summary={result && (moved ? `${result.rows.filter((r) => r.status === 'moved').length} moved` : `${moves} to move`)}
      onClose={onClose}
      actions={
        <>
          <button type="button" class="btn" onClick={onClose}>
            {moved ? 'Close' : 'Cancel'}
          </button>
          {!moved && (
            <button type="button" class="btn pri" disabled={busy || moves === 0 || !!result?.blocked} onClick={() => void run('cutover.apply')}>
              Move
            </button>
          )}
        </>
      }
    >
      {failed && <Refusal text={failed.text} retry={failed.retry} />}
      {result ? (
        <ListView label="What moves" cols="130px 1fr 60px" head={['What', 'Name', 'Result']}>
          {result.rows.map((r) => (
            <Row
              key={r.path}
              title={r.path}
              cells={[
                kinds[r.kind] ?? r.kind,
                <>
                  {fileName(r.path)}
                  {r.reason && <div class="mut">{r.reason}</div>}
                </>,
                r.status,
              ]}
            />
          ))}
        </ListView>
      ) : (
        !failed && <p class="mut">Reading shortcuts…</p>
      )}
    </Dialog>
  );
}
