// The MCP bridge of Settings: where the harness-transcripts server is registered. Asking runs the claude and codex command
// line tools, so it starts only when asked.
import { useState } from 'preact/hooks';
import { BridgeFailure, runJob, type McpRow } from '../../../bridge';
import { statusText } from '../../../shell/statusText';
import './harness.css';

const states: Record<string, string> = {
  registered: 'Registered',
  stale: 'Registered with an old path',
  missing: 'Not registered',
  'no-cli': 'Tool not found',
  'bad-json': 'Config unreadable',
};

const failure = (e: unknown) => (e instanceof BridgeFailure ? statusText(e.code, { message: e.message }).text : String(e));

export function McpBridge() {
  const [rows, setRows] = useState<McpRow[]>();
  const [picked, setPicked] = useState<ReadonlySet<string>>(new Set());
  const [busy, setBusy] = useState('');
  const [failed, setFailed] = useState('');

  const run = async (job: ReturnType<typeof runJob<'mcp.rows'>>) => {
    setFailed('');
    try {
      const { rows: read } = await job.result;
      setRows(read);
      setPicked(new Set(read.filter((r) => r.canRegister && (r.state === 'missing' || r.state === 'stale')).map((r) => r.key)));
    } catch (e) {
      setFailed(failure(e));
    } finally {
      setBusy('');
    }
  };
  const check = () => {
    setBusy('Asking each app…');
    void run(runJob('mcp.rows', undefined, (p) => setBusy(p.text)));
  };
  const apply = (action: 'register' | 'remove', keys: string[]) => {
    setBusy('Working…');
    void run(runJob('mcp.apply', { action, keys }, (p) => setBusy(p.text)));
  };
  const chosen = (can: (r: McpRow) => boolean) => (rows ?? []).filter((r) => picked.has(r.key) && can(r)).map((r) => r.key);
  const register = chosen((r) => r.canRegister);
  const remove = chosen((r) => r.canRemove);
  const toggle = (key: string) => setPicked(new Set(picked.has(key) ? [...picked].filter((k) => k !== key) : [...picked, key]));

  return (
    <div class="mcp">
      {rows?.map((r) => (
        <label class="mcpr" key={r.key} title={r.target}>
          <input type="checkbox" class="cx" checked={picked.has(r.key)} disabled={!!busy || !(r.canRegister || r.canRemove)} onChange={() => toggle(r.key)} />
          <b>{r.name}</b>
          <span class={r.state === 'registered' ? 'ok' : 'mut'}>{states[r.state] ?? r.state}</span>
          {r.reason && <span class="mut why">{r.reason}</span>}
        </label>
      ))}
      {failed && (
        <div class="msg err" role="alert">
          <span class="tx">{failed}</span>
        </div>
      )}
      {busy ? (
        <span class="mut" role="status">{busy}</span>
      ) : (
        <span class="mcpa">
          <button type="button" class="btn" onClick={check}>
            {rows ? 'Check again' : 'Check'}
          </button>
          {rows && (
            <>
              <button type="button" class="btn" disabled={!register.length} onClick={() => apply('register', register)}>
                Register
              </button>
              <button type="button" class="btn" disabled={!remove.length} onClick={() => apply('remove', remove)}>
                Remove
              </button>
            </>
          )}
        </span>
      )}
    </div>
  );
}
