// "Merge chats" (sc21, sc26): preview and "Stage merge". Core joins the transcripts (append) oldest first; the other two ways
// of the mockup wait for their services.
import { signal } from '@preact/signals';
import { useState } from 'preact/hooks';
import type { ChatRow, ChatsListResult } from '../../bridge';
import { Dialog } from '../../components/Dialog';
import { Icon } from '../../components/Icon';
import { ListView, Row } from '../../components/ListView';
import { profileName, stageMerge } from '../../pages/chats/actions/staging';
import { update } from '../../pages/chats/store';
import { profiles } from '../../shell/store';

export const mergeFor = signal<{ profileId: string; chats: ChatRow[]; data: ChatsListResult } | null>(null);

const modes = [
  ['Into the newer', false],
  ['Content · Append', true],
  ['Content · Summary', false],
] as const;

function Open({ profileId, chats, data }: { profileId: string; chats: ChatRow[]; data: ChatsListResult }) {
  const oldestFirst = [...chats].sort((a, b) => (a.activity ?? 0) - (b.activity ?? 0));
  const newest = oldestFirst[oldestFirst.length - 1];
  const [title, setTitle] = useState(`${newest.title} (merged)`);
  const close = () => (mergeFor.value = null);
  const ids = new Set(chats.map((c) => c.id));
  // the rows are in tree order: a child is one level below the last chosen chat above it
  const children: string[] = [];
  let above: number | null = null;
  for (const row of data.chats) {
    if (ids.has(row.id)) above = row.depth;
    else if (above !== null && row.depth === above + 1) children.push(row.title);
    else if (above !== null && row.depth <= above) above = null;
  }
  const running = profiles.value.some((p) => p.harness === 'claude' && p.id === profileId && p.running);

  const stage = () => {
    stageMerge({ profileId, chats: oldestFirst.map((c) => ({ id: c.id, title: c.title })), title: title.trim() });
    update(profileId, { ticked: new Set() });
    close();
  };

  const facts = [
    ['Archived', `${chats.length} chats → Storage > Archived, can be restored`],
    ['Child sessions', children.length ? `${children.length} (${children.map((t) => `‘${t}’`).join(', ')}) move under the new chat` : 'none'],
    ['Runs', 'at Apply, after the moves and re-parents'],
    ['Backups', 'every replaced file first · a failed write takes everything back'],
  ];

  return (
    <Dialog
      title={`Merge ${chats.length} chats · ${profileName(profileId)}`}
      wide
      onClose={close}
      summary={`${chats.length} chats · Append`}
      actions={
        <>
          <button type="button" class="ib bd" aria-label="Cancel" title="Cancel" onClick={close}>
            <Icon name="x" />
          </button>
          <button type="button" class="btn pri" onClick={stage}>
            <Icon name="merge" />
            Stage merge
          </button>
        </>
      }
    >
      <div class="seg" role="radiogroup" aria-label="How to merge" style={{ alignSelf: 'flex-start' }}>
        {modes.map(([label, on]) => (
          <button type="button" role="radio" aria-checked={on} aria-pressed={on} disabled={!on} title={on ? undefined : 'Available in a later version'}>
            {label}
          </button>
        ))}
      </div>
      <ListView label="Chats to merge, oldest first" cols="minmax(0,1fr) 90px 190px" head={['Chat (oldest first)', 'Last active', 'Result']}>
        {oldestFirst.map((c, i) => (
          <Row
            key={c.id}
            cells={[
              c.title,
              <span class="tm">{c.when}</span>,
              <span class="ds skip">
                <Icon name="archive" />
                Joined {i + 1} of {chats.length} · archive
              </span>,
            ]}
          />
        ))}
      </ListView>
      <dl class="kv">
        <dt>Resulting chat</dt>
        <dd>
          <input type="text" class="ttl-in" aria-label="Title of the new chat" value={title} onInput={(e) => setTitle(e.currentTarget.value)} />
        </dd>
        {facts.map(([name, value]) => (
          <>
            <dt>{name}</dt>
            <dd>{value}</dd>
          </>
        ))}
      </dl>
      <div class="msg inf">
        <Icon name="warn" />
        <span class="tx">Unofficial format. Claude compacts the long result; history a chat had already compacted stays only in the archive.</span>
      </div>
      {running && (
        <div class="msg inf">
          <Icon name="warn" />
          <span class="tx">‘{profileName(profileId)}’ is running: at Apply it closes, the merge runs, and it opens again.</span>
        </div>
      )}
    </Dialog>
  );
}

export function MergeDialog() {
  const p = mergeFor.value;
  return p && <Open {...p} />;
}
