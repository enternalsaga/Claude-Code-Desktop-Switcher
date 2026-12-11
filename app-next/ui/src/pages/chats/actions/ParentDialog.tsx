// "Set parent…" (sc20): pick a parent from the profile's chats, or make the ticked ones top level. The result is only staged.
import { signal } from '@preact/signals';
import { useState } from 'preact/hooks';
import type { ChatRow, ChatsListResult } from '../../../bridge';
import { Dialog } from '../../../components/Dialog';
import { Icon } from '../../../components/Icon';
import { ListView, Row } from '../../../components/ListView';
import { update } from '../store';
import { profileName, stageParent, type ChatRef } from './staging';

export const parentFor = signal<{ profileId: string; chats: ChatRef[]; data: ChatsListResult; untick?: () => void } | null>(null);

/** The chats that can take these: all but themselves and what is under them. The rows are in tree order. */
export function candidates(rows: ChatRow[], moving: Set<string>): ChatRow[] {
  let under: number | null = null;
  return rows.filter((row) => {
    if (under !== null && row.depth > under) return false;
    under = moving.has(row.id) ? row.depth : null;
    return under === null;
  });
}

function Open({ profileId, chats, data, untick }: NonNullable<typeof parentFor.value>) {
  const [pick, setPick] = useState('');
  const [query, setQuery] = useState('');
  const close = () => (parentFor.value = null);
  const q = query.trim().toLowerCase();
  const rows = candidates(data.chats, new Set(chats.map((c) => c.id))).filter((r) => !q || r.title.toLowerCase().includes(q));
  const chosen = rows.find((r) => r.id === pick);
  const folder = (key: string) => data.projects.find((p) => p.key === key)?.name ?? '';

  const stage = (parent: ChatRef | null) => {
    stageParent(profileId, chats, parent);
    if (untick) untick();
    else update(profileId, { ticked: new Set() });
    close();
  };

  return (
    <Dialog
      title={`Set parent of ${chats.length} chat${chats.length > 1 ? 's' : ''} · ${profileName(profileId)}`}
      onClose={close}
      summary={chosen ? `Under ‘${chosen.title}’ · staged until Apply` : 'Pick a parent, or make them top level'}
      actions={
        <>
          <button type="button" class="ib bd" aria-label="Cancel" title="Cancel" onClick={close}>
            <Icon name="x" />
          </button>
          <button type="button" class="btn" onClick={() => stage(null)}>
            <Icon name="top" />
            Make top level
          </button>
          <button type="button" class="btn pri" disabled={!chosen} onClick={() => stage({ id: chosen!.id, title: chosen!.title })}>
            <Icon name="tree" />
            Set parent
          </button>
        </>
      }
    >
      <div class="meta">Moving: {chats.map((c) => `‘${c.title}’`).join(', ')}</div>
      <label class="srch wide">
        <Icon name="search" />
        <input type="search" placeholder="Search parent" aria-label="Search parent" value={query} onInput={(e) => setQuery(e.currentTarget.value)} />
      </label>
      <ListView label="Choose a parent" cols="30px minmax(0,1fr) 190px 84px" head={['', 'Title', 'Folder', 'Last active']}>
        {rows.map((row) => (
          <Row
            key={row.id}
            class={row.id === pick ? 'pk' : undefined}
            onClick={() => setPick(row.id)}
            cells={[
              <input type="radio" class="cx" name="parent" checked={row.id === pick} aria-label={`Parent ${row.title}`} onChange={() => setPick(row.id)} />,
              <span style={{ paddingLeft: `${row.depth * 18}px` }}>{row.title}</span>,
              folder(row.project),
              <span class="tm">{row.when}</span>,
            ]}
          />
        ))}
      </ListView>
    </Dialog>
  );
}

export function ParentDialog() {
  const p = parentFor.value;
  return p && <Open {...p} />;
}
