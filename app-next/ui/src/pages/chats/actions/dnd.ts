// Drag chats onto another profile in the sidebar: stages a move. The tree gestures are a later lane (UI-14).
import { stateOf, update } from '../store';
import { stageMove, type ChatRef } from './staging';

const type = 'application/x-chats';
let source = '';

/** Dragging a ticked chat takes all ticked ones. */
export function startDrag(e: DragEvent, profileId: string, chatId: string) {
  const { ticked, data } = stateOf(profileId);
  const ids = ticked.has(chatId) ? ticked : new Set([chatId]);
  const chats: ChatRef[] = (data?.chats ?? []).filter((c) => ids.has(c.id)).map((c) => ({ id: c.id, title: c.title }));
  source = profileId;
  e.dataTransfer!.setData(type, JSON.stringify(chats));
  e.dataTransfer!.effectAllowed = 'copy';
}

const targetOf = (e: DragEvent) => {
  if (!e.dataTransfer?.types.includes(type)) return null;
  const el = (e.target as Element).closest<HTMLElement>('[data-profile]');
  return el && el.dataset.profile !== source ? el : null;
};

const unmark = () => document.querySelectorAll('.side .da').forEach((el) => el.classList.remove('da'));

/** Listens on the document, so the sidebar needs no code of its own. Returns the remover. */
export function listenForDrops(): () => void {
  const over = (e: DragEvent) => {
    const el = targetOf(e);
    unmark();
    if (!el) return;
    e.preventDefault();
    el.classList.add('da');
  };
  const drop = (e: DragEvent) => {
    const el = targetOf(e);
    unmark();
    if (!el) return;
    e.preventDefault();
    stageMove(source, el.dataset.profile!, JSON.parse(e.dataTransfer!.getData(type)) as ChatRef[]);
    update(source, { ticked: new Set() });
  };
  const handlers = { dragover: over, drop, dragend: unmark } as const;
  for (const [name, handler] of Object.entries(handlers)) document.addEventListener(name, handler as EventListener);
  return () => {
    for (const [name, handler] of Object.entries(handlers)) document.removeEventListener(name, handler as EventListener);
  };
}
