// "Drive sync preview" (sc10): Pull and Push tabs, one row per action with reason and From. Nothing is sent or fetched until
// the primary button, and only what the list showed. A chat changed on both waits for a choice.
import { useEffect, useState } from 'preact/hooks';
import { runJob, type SyncPlanRow, type SyncPullView, type SyncPushView, type SyncResultRow } from '../../bridge';
import { Dialog } from '../../components/Dialog';
import { Icon, type IconName } from '../../components/Icon';
import { ListView, Row } from '../../components/ListView';
import { refreshChats } from '../../pages/chats/store';
import { drive, failureText, refreshDrive } from '../../pages/drive/store';
import { ResultList } from './ResultList';
import { openSetup, syncFor, type SyncRequest } from './store';
import './sync.css';

type Tab = SyncRequest['tab'];
type Scope = 'ticked' | 'all-newer';

const actions: Record<string, [label: string, icon: IconName, tone: string]> = {
  pull: ['Pull', 'pull', 'pull'],
  push: ['Push', 'push', 'push'],
  skip: ['Skip', 'x', 'skip'],
  conflict: ['Conflict', 'warn', 'both'],
};

function usePlans(r: SyncRequest) {
  const [pull, setPull] = useState<SyncPullView>();
  const [push, setPush] = useState<Partial<Record<Scope, SyncPushView>>>({});
  const [error, setError] = useState('');
  useEffect(() => {
    const fail = (e: unknown) => setError(failureText(e));
    const jobs = [runJob('sync.pull.plan', { profileId: r.profileId, chatKeys: r.keys.length ? r.keys : null })];
    jobs[0].result.then((v) => setPull(v as SyncPullView), fail);
    for (const scope of ['ticked', 'all-newer'] as Scope[]) {
      const job = runJob('sync.push.plan', { profileId: r.profileId, scope, chatIds: r.ticked });
      job.result.then((v) => setPush((all) => ({ ...all, [scope]: v })), fail);
      jobs.push(job as never);
    }
    return () => jobs.forEach((job) => job.cancel());
  }, []);
  return { pull, push, error };
}

function Line({ row, choice, onChoice }: { row: SyncPlanRow; choice: string; onChoice: (value: string) => void }) {
  const [label, icon, tone] = actions[row.action];
  return (
    <Row
      class={row.action === 'skip' ? 'mu' : undefined}
      cells={[
        <span class={`ds ${tone}`}>
          <Icon name={icon} />
          {label}
        </span>,
        row.title,
        <span title={row.from}>{row.from}</span>,
        row.action === 'conflict' ? (
          <select class="cmb" aria-label={`Changed on both: ${row.title}`} value={choice} onChange={(e) => onChoice(e.currentTarget.value)}>
            <option value="cancel">Changed on both · leave it</option>
            <option value="handoff">Bring theirs in as a new chat</option>
            <option value="push">Keep mine as the latest</option>
          </select>
        ) : (
          row.reason
        ),
      ]}
    />
  );
}

function Open({ request }: { request: SyncRequest }) {
  const { pull, push, error } = usePlans(request);
  const [tab, setTab] = useState<Tab>(request.tab);
  const [scope, setScope] = useState<Scope>('ticked');
  const [choices, setChoices] = useState<Record<string, string>>({});
  const [busy, setBusy] = useState('');
  const [failed, setFailed] = useState('');
  const [done, setDone] = useState<{ rows: SyncResultRow[]; titles: Map<string, string> }>();
  const close = () => (syncFor.value = null);

  const view = tab === 'pull' ? pull : push[scope];
  const rows = view?.rows ?? [];
  const chosen = (row: SyncPlanRow) => row.action === 'conflict' && (choices[row.chatKey] ?? 'cancel') !== 'cancel';
  const going = (v: SyncPullView | SyncPushView | undefined) => (v?.rows ?? []).filter((r) => r.action === 'pull' || r.action === 'push' || chosen(r));
  const n = going(view).length;
  const count = (action: string) => rows.filter((r) => r.action === action).length;

  async function apply() {
    const keys = new Set(going(view).map((r) => r.chatKey));
    const titles = new Map(rows.map((r) => [r.chatKey, r.title]));
    const results: SyncResultRow[] = [];
    setBusy(tab === 'pull' ? 'Pulling…' : 'Pushing…');
    setFailed('');
    try {
      if (tab === 'push') {
        const plan = push[scope]!;
        const send = plan.plan.rows.filter((r) => r.action === 'push' && keys.has(r.chatKey));
        if (send.length) results.push(...(await runJob('sync.push.apply', { plan: { ...plan.plan, rows: send } }).result).rows);
      }
      // a conflict is settled by the pull path, from either tab
      const source = tab === 'pull' ? pull!.plan : push[scope]!.conflicts;
      const take = source.rows.filter((r) => keys.has(r.chatKey));
      if (take.length) results.push(...(await runJob('sync.pull.apply', { plan: { ...source, rows: take }, choices }).result).rows);
      setDone({ rows: results, titles });
    } catch (e) {
      setFailed(failureText(e));
    } finally {
      setBusy('');
      void refreshChats(request.profileId, true);
      if (drive.value) void refreshDrive();
    }
  }

  const summary = done || !view ? '' : [tab === 'pull' ? `${n} to pull` : `${n} to push`, `${count('skip')} skipped`, `${count('conflict')} conflict`].join(' · ');
  const message = failed || error;

  return (
    <Dialog
      title="Drive sync preview"
      wide
      onClose={() => !busy && close()}
      summary={busy || summary}
      actions={
        <>
          <button type="button" class="ib bd" aria-label={done ? 'Close' : 'Cancel'} title={done ? 'Close' : 'Cancel'} disabled={!!busy} onClick={close}>
            <Icon name="x" />
          </button>
          {!done && (
            <button type="button" class="btn pri" disabled={!n || !view || !!busy} onClick={() => void apply()}>
              <Icon name={tab} />
              {tab === 'pull' ? 'Pull' : 'Push'} {n}
            </button>
          )}
        </>
      }
    >
      {message && (
        <div class="msg err" role="alert">
          <Icon name="warn" />
          <span class="tx">{message}</span>
          <button type="button" class="btn" onClick={() => { close(); openSetup(); }}>
            Drive settings
          </button>
        </div>
      )}
      {done ? (
        <ResultList rows={done.rows} titles={done.titles} />
      ) : (
        <>
          <div class="tabs" role="tablist">
            {(['pull', 'push'] as Tab[]).map((t) => {
              const v = t === 'pull' ? pull : push[scope];
              return (
                <button type="button" role="tab" aria-selected={tab === t} onClick={() => setTab(t)}>
                  <Icon name={t} />
                  {t === 'pull' ? 'Pull' : 'Push'}
                  {v ? ` · ${going(v).length}` : ''}
                </button>
              );
            })}
          </div>
          {tab === 'push' && (
            <div class="seg" role="radiogroup" aria-label="Push scope" style={{ alignSelf: 'flex-start' }}>
              {(['ticked', 'all-newer'] as Scope[]).map((s) => (
                <button type="button" role="radio" aria-checked={scope === s} aria-pressed={scope === s} onClick={() => setScope(s)}>
                  {s === 'ticked' ? `Ticked chats (${request.ticked.length})` : `All chats newer here${push[s] ? ` (${push[s]!.rows.filter((r) => r.action === 'push').length})` : ''}`}
                </button>
              ))}
            </div>
          )}
          <ListView label={`${tab === 'pull' ? 'Pull' : 'Push'} plan`} cols="96px minmax(0,1fr) 220px 250px" head={['Action', 'Title', 'From', 'Reason']}>
            {rows.map((row) => <Line key={row.chatKey} row={row} choice={choices[row.chatKey] ?? 'cancel'} onChoice={(value) => setChoices((all) => ({ ...all, [row.chatKey]: value }))} />)}
            {!rows.length && <div class="emp">{!view ? (message ? '' : 'Reading Drive…') : tab === 'push' ? 'Nothing to push.' : 'Nothing on Drive for this.'}</div>}
          </ListView>
        </>
      )}
    </Dialog>
  );
}

export function SyncDialog() {
  const request = syncFor.value;
  return request && <Open request={request} />;
}
