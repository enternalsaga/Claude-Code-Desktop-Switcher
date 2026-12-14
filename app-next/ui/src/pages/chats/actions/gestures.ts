// What a drag in the chats tree or into the To pane stages (UI-14, UI-13). Every gesture only stages; Apply writes.
import type { ChatsListResult } from '../../../bridge';
import type { Drop } from '../../../components/treeDrag/drop';
import { parentOf } from '../../../components/treeDrag/tree';
import { startDrag } from '../../../components/treeDrag/treeDrag';
import { dragGroup, dropHighlight, litRows } from '../../../components/selection';
import { mergeFor } from '../../../dialogs/merge/MergeDialog';
import { stateOf, update } from '../store';
import { busy } from './apply';
import { headerDrop } from '../relocate';
import { startRelocate } from './Relocate';
import { profileName, stageMove, stageParent, stageTo, unstageParent } from './staging';
import { idsOf, profileOf, whyNot } from './targets';

/** Dragging a chat takes the highlighted group it is in, else all ticked ones when it is ticked, else itself (UI-46). `data` is the tree as it is drawn, with the staged re-parents. */
export function dragChat(e: MouseEvent, profileId: string, chatId: string, data: ChatsListResult, to?: { profile: string; data: ChatsListResult }) {
  if (busy()) return;
  const { ticked, data: read } = stateOf(profileId);
  const list = to ? 'from' : 'chats';
  const { ids, by } = dragGroup(data.chats.map((c) => c.id), litRows(list), ticked, chatId);
  const { harness, id: owner } = idsOf(profileId);
  // a drop on a folder's header relocates: in a profile's own list only, not in the From pane
  const header = to || harness === 'agy' ? undefined : (folder: string) => headerDrop(
    { rows: read!.chats, projects: read!.projects, ids, list, sameList: true, harness }, folder,
    (id) => data.chats.find((c) => c.id === id)?.project, (id) => !!parentOf(data.chats, id));
  // nothing but Relocate takes a Codex chat, so it is dragged only where a header can take it
  const foldersOnly = harness !== 'claude';
  if (foldersOnly && !header) return;
  // after a staged drop the group that was dragged is done with
  const clear = () => (by === 'highlight' ? dropHighlight(list) : update(profileId, { ticked: new Set() }));
  const title = (id: string) => (data.chats.find((c) => c.id === id) ?? to?.data.chats.find((c) => c.id === id))?.title ?? id;
  const refs = (list: string[]) => list.map((id) => ({ id, title: title(id) }));

  // into the To pane: a copy, under the chat it was dropped on; Alt copies and then merges there
  const copy = (drop: Drop, pane: NonNullable<typeof to>) => {
    // into another app a chat only moves: no parent and no merge there
    if (idsOf(pane.profile).harness !== 'claude') {
      const [from, target] = [profileOf(profileId), profileOf(pane.profile)];
      if (!from || !target || whyNot(from, target, ids.length)) return;
      stageTo(profileId, target, refs(ids));
      clear();
      return;
    }
    if (drop.mode === 'merge') {
      const there = new Set(pane.data.chats.map((c) => c.id));
      const chosen = new Set([...ids, drop.over]);
      const chats = [...pane.data.chats.filter((c) => chosen.has(c.id)), ...data.chats.filter((c) => ids.includes(c.id) && !there.has(c.id))];
      const onStaged = () => {
        stageMove(profileId, pane.profile, refs(ids));
        clear();
      };
      mergeFor.value = { profileId: pane.profile, mode: 'newer', fromDrop: true, data: pane.data, chats, onStaged };
      return;
    }
    const parent = drop.mode === 'attach' ? drop.over : drop.mode === 'line' ? drop.parent : '';
    // UI-58: what a move cannot change is left out and stays ticked
    const skipped = stageTo(profileId, profileOf(pane.profile)!, refs(ids), parent ? { id: parent, title: title(parent) } : undefined);
    if (skipped.length) update(profileId, { ticked: new Set(skipped) });
    else clear();
  };

  const onDrop = (drop: Drop) => {
    // Relocate's own confirmation, at once; the highlight and the ticks stay, as when it is cancelled
    if (drop.mode === 'folder') return void startRelocate(harness, refs(ids).map((c) => ({ profileId: owner, chatId: c.id, title: c.title })), drop.folder);
    if ('other' in drop && drop.other) return copy(drop, to!);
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
    clear();
  };

  const second = to && { list: 'to', profile: to.profile, rows: to.data.chats };
  startDrag(e, { list, profile: profileId, ids, rows: data.chats, to: second, header, foldersOnly, title, profileName, onDrop });
}
