// Rename (UI-36): a typed name for one chat, find and replace with a prefix and a suffix for several. It writes at once,
// with no staging; every row says what became of it.
import { useState } from 'preact/hooks';
import type { RenameResult } from '../../../bridge';
import { Dialog } from '../../../components/Dialog';
import { Icon } from '../../../components/Icon';
import { ListView, Row } from '../../../components/ListView';
import { preview, type Rule } from '../rename';
import { reasonText } from './reasons';
import { failureOf, renameFor, renameLater, reread, writeNames, type RenameAsk } from './renaming';

const empty: Rule = { find: '', replace: '', prefix: '', suffix: '' };
const labels: [keyof Rule, string][] = [['find', 'Find'], ['replace', 'Replace with'], ['prefix', 'Prefix'], ['suffix', 'Suffix']];

const key = (r: { profileId: string; chatId: string }) => `${r.profileId}/${r.chatId}`;
const said = (r: RenameResult) => (r.status === 'done' ? 'Renamed' : r.reason === 'unchanged' ? 'Skipped: Unchanged' : reasonText(r.reason));

function Open({ harness, targets }: RenameAsk) {
  const single = targets.length === 1;
  const [rule, setRule] = useState(empty);
  const [typed, setTyped] = useState(targets[0].title);
  const [results, setResults] = useState<RenameResult[]>();
  const [writing, setWriting] = useState(false);
  const [error, setError] = useState('');
  const close = () => (renameFor.value = null);
  const rows = preview(targets, rule, single ? typed : undefined);
  const write = rows.filter((r) => !r.skip);

  const items = () => write.map((r) => ({ profileId: r.target.profileId, chatId: r.target.chatId, title: r.next }));
  const later = results && renameLater(harness, items(), results);

  const apply = async () => {
    if (writing || results || !write.length) return;
    setWriting(true);
    try {
      setResults(await writeNames(harness, items()));
      reread(harness, targets);
    } catch (e) {
      setError(failureOf(e));
    } finally {
      setWriting(false);
    }
  };

  const note = (row: (typeof rows)[number]) => {
    if (!results) return row.skip && `Skipped: ${row.skip}`;
    const result = results.find((r) => key(r) === key(row.target));
    return result ? said(result) : `Skipped: ${row.skip}`;
  };
  const count = results ? results.filter((r) => r.status === 'done').length : write.length;

  return (
    <Dialog
      wide
      title={single ? 'Rename chat' : `Rename ${targets.length} chats`}
      onClose={close}
      summary={error || (results ? `${count} renamed, ${targets.length - count} not` : `${count} to rename, ${targets.length - count} skipped`)}
      actions={
        <>
          <button type="button" class="ib bd" aria-label={results ? 'Close' : 'Cancel'} title={results ? 'Close' : 'Cancel'} onClick={close}>
            <Icon name="x" />
          </button>
          {later && (
            <button type="button" class="btn" onClick={() => void later.run().then((queued) => queued && close())}>
              <Icon name="clock" />
              {later.label}
            </button>
          )}
          {!results && (
            <button type="button" class="btn pri" disabled={writing || !write.length} onClick={() => void apply()}>
              <Icon name="check" />
              {writing ? 'Renaming…' : `Rename ${count}`}
            </button>
          )}
        </>
      }
    >
      <form
        onSubmit={(e) => {
          e.preventDefault();
          void apply();
        }}
      >
        {single ? (
          <label class="fld">
            <span>New name</span>
            <input type="text" value={typed} autofocus disabled={!!results} onInput={(e) => setTyped(e.currentTarget.value)} onFocus={(e) => e.currentTarget.select()} />
          </label>
        ) : (
          <div class="rnrule">
            {labels.map(([name, label]) => (
              <label class="fld" key={name}>
                <span>{label}</span>
                <input type="text" value={rule[name]} autofocus={name === 'find'} disabled={!!results} onInput={(e) => setRule({ ...rule, [name]: e.currentTarget.value })} />
              </label>
            ))}
          </div>
        )}
        {/* Enter submits a form of several fields only when it has a submit button */}
        <button type="submit" hidden />
      </form>
      <ListView label="Preview" cols="minmax(0,1fr) minmax(0,1fr) minmax(0,1fr)" head={['Title now', 'New title', results ? 'Result' : '']}>
        {rows.map((row) => (
          <Row
            key={key(row.target)}
            cells={[
              <span title={row.target.title}>{row.target.title}</span>,
              <span title={row.next}>{row.skip ? '—' : row.next}</span>,
              <span class="meta" title={note(row) || undefined}>{note(row)}</span>,
            ]}
          />
        ))}
      </ListView>
    </Dialog>
  );
}

export function RenameDialog() {
  const ask = renameFor.value;
  return ask && <Open {...ask} />;
}
