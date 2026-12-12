// One drag with the mouse (not HTML drag and drop: Alt must change the drop while the pointer stands still, and Esc cancels).
// The marks are put on the DOM directly, so that a long list is not drawn again on every move.
import { signal } from '@preact/signals';
import { chipOf, hintOf, hitDrop, type Drop, type Source } from './drop';
import './treeDrag.css';

/** What the drop would do; "" while nothing is dragged. */
export const dragHint = signal('');

export interface Drag extends Source {
  title: (id: string) => string;
  profileName: (id: string) => string;
  onDrop: (drop: Drop) => void;
}

const marks = ['da', 'dm', 'dg', 'dl-top', 'dl-bottom', 'dno'];
const edge = 28;

function unmark() {
  for (const name of marks) document.querySelectorAll(`.${name}`).forEach((el) => el.classList.remove(name));
}

function mark(drop: Drop, drag: Drag) {
  unmark();
  for (const id of drag.ids) document.querySelector(`#${drag.list} [data-chat="${id}"]`)?.classList.add('dg');
  if (drop.mode === 'attach' || drop.mode === 'top' || drop.mode === 'profile' || drop.mode === 'folder') drop.el.classList.add('da');
  if (drop.mode === 'no') document.documentElement.classList.add('dno');
  if (drop.mode === 'merge') drop.el.classList.add('dm');
  if (drop.mode === 'line') {
    drop.el.style.setProperty('--dl', `${drop.left}px`);
    drop.el.classList.add(`dl-${drop.edge}`);
  }
}

/** Call from a row's mousedown. Nothing happens until the pointer has moved a few pixels. */
export function startDrag(down: MouseEvent, drag: Drag) {
  if (down.button !== 0 || (down.target as Element).closest('input,button')) return;
  down.preventDefault();
  let on = false;
  let alt = down.altKey;
  let at = { x: down.clientX, y: down.clientY };
  let drop: Drop = { mode: 'none' };
  let chip: HTMLElement | null = null;
  let scroll = 0;

  const show = () => {
    drop = hitDrop(at.x, at.y, alt, drag);
    mark(drop, drag);
    dragHint.value = hintOf(drop, drag, drag.title, drag.profileName);
    chip!.textContent = chipOf(drop, drag.ids, drag.title);
    chip!.className = `dchip${drop.mode === 'merge' ? ' m' : ''}`;
    chip!.hidden = drop.mode === 'none' || drop.mode === 'no';
    chip!.style.left = `${Math.min(at.x + 14, window.innerWidth - chip!.offsetWidth - 8)}px`;
    chip!.style.top = `${at.y + 12}px`;
  };

  // near the top or bottom of the list it scrolls under the pointer
  const autoScroll = () => {
    const list = [drag.list, drag.to?.list]
      .map((id) => (id ? document.getElementById(id) : null))
      .find((el) => el && at.x >= el.getBoundingClientRect().left && at.x <= el.getBoundingClientRect().right);
    if (!list) return;
    const box = list.getBoundingClientRect();
    // the top zone starts under the sticky header
    const by = at.y > box.top && at.y < box.top + 24 + edge / 2 ? -14 : at.y > box.bottom - edge && at.y < box.bottom + edge ? 14 : 0;
    if (!by) return;
    list.scrollTop += by;
    show();
  };

  const end = () => {
    window.clearInterval(scroll);
    for (const [name, handler] of handlers) window.removeEventListener(name, handler, true);
    chip?.remove();
    unmark();
    dragHint.value = '';
  };

  const move = (e: MouseEvent) => {
    at = { x: e.clientX, y: e.clientY };
    alt = e.altKey;
    if (!on) {
      if (Math.hypot(at.x - down.clientX, at.y - down.clientY) < 5) return;
      on = true;
      chip = document.body.appendChild(document.createElement('div'));
      chip.setAttribute('aria-hidden', 'true');
      scroll = window.setInterval(autoScroll, 60);
    }
    show();
  };

  const up = () => {
    const done = on;
    if (done) show();
    const result = drop;
    end();
    if (!done) return;
    // the click that follows a drag is not a click on what lies there
    const swallow = (e: Event) => e.stopPropagation();
    window.addEventListener('click', swallow, true);
    window.setTimeout(() => window.removeEventListener('click', swallow, true), 0);
    if (result.mode !== 'none' && result.mode !== 'no') drag.onDrop(result);
  };

  const key = (e: KeyboardEvent) => {
    if (e.key === 'Escape') {
      e.preventDefault();
      e.stopPropagation();
      end();
    } else if (e.key === 'Alt' && on) {
      e.preventDefault();
      alt = e.type === 'keydown';
      show();
    }
  };

  const handlers = [['mousemove', move], ['mouseup', up], ['keydown', key], ['keyup', key], ['blur', end]] as [string, EventListener][];
  for (const [name, handler] of handlers) window.addEventListener(name, handler, true);
}
