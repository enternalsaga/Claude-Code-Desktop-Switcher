// How a Pull or Push ended, one line per chat. A handoff gives the prompt that opens it.
import type { SyncResultRow } from '../../bridge';
import { ListView, Row } from '../../components/ListView';
import { reasonText } from '../../pages/chats/actions/reasons';

const words: Record<string, string> = {
  pushed: 'Pushed',
  copied: 'Pulled',
  updated: 'Updated',
  renamed: 'Renamed',
  exists: 'Already there',
  same: 'Unchanged',
  cancelled: 'Left as it was',
  'pushed-mine': 'Yours is now the latest',
  handoff: 'Handoff file made',
  'row-gone': 'No longer on Drive',
  skipped: 'Skipped',
  failed: 'Failed',
};

const text = (row: SyncResultRow) => {
  if (row.status === 'needs-root') return `Add the folder root “${row.root}” in Drive settings, then pull again.`;
  const word = words[row.status] ?? row.status;
  const why = row.reason ? reasonText(row.reason) || row.reason : '';
  return [word, why, row.cwdMissing ? 'its folder is not on this computer' : ''].filter(Boolean).join(' · ');
};

export function ResultList({ rows, titles }: { rows: SyncResultRow[]; titles: Map<string, string> }) {
  return (
    <ListView label="Result" cols="minmax(0,1fr) minmax(0,1fr) 110px" head={['Title', 'Result', '']}>
      {rows.map((row) => (
        <Row
          key={row.chatKey}
          cells={[
            titles.get(row.chatKey) ?? row.chatKey,
            <span title={row.path ?? text(row)}>{text(row)}</span>,
            row.prompt ? (
              <button type="button" class="btn" title={row.prompt} onClick={() => void navigator.clipboard.writeText(row.prompt!)}>
                Copy prompt
              </button>
            ) : (
              ''
            ),
          ]}
        />
      ))}
      {!rows.length && <div class="emp">Nothing was changed.</div>}
    </ListView>
  );
}
