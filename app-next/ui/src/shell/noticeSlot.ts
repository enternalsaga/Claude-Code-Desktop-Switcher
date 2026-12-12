// Which notice the one-line band shows, and which wait behind its "+N".
import type { Notice } from './store';

/** The newest urgent notice (a warning, or one that needs action), else the newest one (showNotice appends);
 * the others newest first. */
export function noticeSlot(list: Notice[]) {
  const newest = [...list].reverse();
  const urgent = (n: Notice) => n.kind === 'warn' || !!n.needsAction;
  const shown = newest.find(urgent) ?? newest[0];
  const rest = newest.filter((n) => n !== shown);
  return { shown, rest, restUrgent: rest.some(urgent) };
}
