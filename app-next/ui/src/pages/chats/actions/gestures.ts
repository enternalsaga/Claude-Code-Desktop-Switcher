// What a drag in the chats tree stages (UI-14). Every gesture only stages; Apply writes.
import type { ChatsListResult } from '../../../bridge';
import type { Drop } from '../../../components/treeDrag/drop';
import { parentOf } from '../../../components/treeDrag/tree';
import { startDrag } from '../../../components/treeDrag/treeDrag';
import { mergeFor } from '../../../dialogs/merge/MergeDialog';
import { stateOf, update } from '../store';
import { busy } from './apply';
import { profileName, stageMove, stageParent, unstageParent } from './staging';

/** Dragging a ticked chat takes all ticked ones. `data` is the tree as it is drawn, with the staged re-parents. */
export function dragChat(e: MouseEvent, profileId: string, chatId: string, data: ChatsListResult) {
  if (busy()) return;
  const { ticked, data: read } = stateOf(profileId);
  const ids = ticked.has(chatId) ? data.chats.filter((c) => ticked.has(c.id)).map((c) => c.id) : [chatId];
  const title = (id: string) => data.chats.find((c) => c.id === id)?.title ?? id;
  const refs = (list: string[]) => list.map((id) => ({ id, title: title(id) }));

  const onDrop = (drop: Drop) => {
    if (drop.mode === 'profile') stageMove(profileId, drop.profile, refs(ids));
    else if (drop.mode === 'merge') {
      const chosen = new Set([...ids, drop.over]);
      mergeFor.value = { profileId, mode: 'newer', fromDrop: true, data, chats: data.chats.filter((c) => chosen.has(c.id)) };
      return;
    } else if (drop.mode === 'attach' || drop.mode === 'line' || drop.mode === 'top') {
      const parent = drop.mode === 'attach' ? drop.over : drop.mode === 'line' ? drop.parent : '';
      // a child of a dragged chat goes with it
      const roots = ids.filter((id) => {
        for (let up = parentOf(data.chats, id); up; up = parentOf(data.chats, up)) if (ids.includes(up)) return false;
        return true;
      });
      const changed = roots.filter((id) => parentOf(data.chats, id) !== parent);
      if (!changed.length) return;
      // back where it is on disk: nothing is left to do for it
      const back = changed.filter((id) => parentOf(read!.chats, id) === parent);
      unstageParent(profileId, back);
      stageParent(profileId, refs(changed.filter((id) => !back.includes(id))), parent ? { id: parent, title: title(parent) } : null);
    } else return;
    update(profileId, { ticked: new Set() });
  };

  startDrag(e, { list: 'chats', profile: profileId, ids, rows: data.chats, title, profileName, onDrop });
}
