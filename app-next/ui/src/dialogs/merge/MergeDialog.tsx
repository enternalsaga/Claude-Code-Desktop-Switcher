// "Merge chats" (sc21, sc26): preview and "Stage merge". Into the newer keeps the newest chat and archives the others;
// Append joins the transcripts into a new chat, oldest first. Summary waits for its service.
import { signal } from '@preact/signals';
import { useState } from 'preact/hooks';
import type { ChatRow, ChatsListResult } from '../../bridge';
import { Dialog } from '../../components/Dialog';
import { Icon } from '../../components/Icon';
import { ListView, Row } from '../../components/ListView';
import { profileName, stageMerge, type MergeMode } from '../../pages/chats/actions/staging';
import { update } from '../../pages/chats/store';
import { profiles } from '../../shell/store';

export const mergeFor = signal<{ profileId: string; mode: MergeMode; chats: ChatRow[]; data: ChatsListResult; fromDrop?: boolean; onStaged?: () => void; untick?: () => void } | null>(null);

const modes: [label: string, mode: MergeMode | null][] = [
  ['Into the newer', 'newer'],
  ['Content · Append', 'append'],
  ['Content · Summary', null],
];

function Open({ profileId, mode: first, chats, data, fromDrop, onStaged, untick }: NonNullable<typeof mergeFor.value>) {
  const [mode, setMode] = useState(first);
  const newer = mode === 'newer';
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
    stageMerge({ profileId, mode, chats: oldestFirst.map((c) => ({ id: c.id, title: c.title })), title: newer ? '' : title.trim() });
    if (untick) untick();
    else update(profileId, { ticked: new Set() });
    onStaged?.();
    close();
  };

  const facts = [
    ['Archived', `${newer ? chats.length - 1 : chats.length} chat${newer && chats.length === 2 ? '' : 's'} → Storage > Archived, can be restored`],
    ['Child sessions', children.length ? `${children.length} (${children.map((t) => `‘${t}’`).join(', ')}) move under the ${newer ? 'kept' : 'new'} chat` : 'none'],
    ['Runs', 'at Apply, after the moves and re-parents'],
    ['Backups', newer ? 'every archived chat is in the archive before its record goes' : 'every replaced file first · a failed write takes everything back'],
  ];

  return (
    <Dialog
      title={`Merge ${chats.length} chats · ${profileName(profileId)}`}
      wide
      onClose={close}
      summary={`${chats.length} chats · ${newer ? 'Into the newer' : 'Append'}${fromDrop ? ' · from a drop' : ''}`}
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
        {modes.map(([label, value]) => (
          <button type="button" role="radio" aria-checked={value === mode} aria-pressed={value === mode} disabled={!value} title={value ? undefined : 'Available in a later version'} onClick={() => value && setMode(value)}>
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
                <Icon name={newer && c === newest ? 'check' : 'archive'} />
                {newer ? (c === newest ? 'Kept' : 'Archive') : `Joined ${i + 1} of ${chats.length} · archive`}
              </span>,
            ]}
          />
        ))}
      </ListView>
      <dl class="kv">
        <dt>Resulting chat</dt>
        <dd>
          {newer ? `‘${newest.title}’, unchanged` : (
            <input type="text" class="ttl-in" aria-label="Title of the new chat" value={title} onInput={(e) => setTitle(e.currentTarget.value)} />
          )}
        </dd>
        {facts.map(([name, value]) => (
          <>
            <dt>{name}</dt>
            <dd>{value}</dd>
          </>
        ))}
      </dl>
      {!newer && (
        <div class="msg inf">
          <Icon name="warn" />
          <span class="tx">Unofficial format. Claude compacts the long result; history a chat had already compacted stays only in the archive.</span>
        </div>
      )}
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
