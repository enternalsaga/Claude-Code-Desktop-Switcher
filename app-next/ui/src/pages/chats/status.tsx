// The status line under a chats list.
import { tickedText } from '../../components/selection';
import { dragHint } from '../../components/treeDrag/treeDrag';
import type { ProfileChats } from './store';
import type { View } from './view';

export function status(state: ProfileChats, view: View | undefined) {
  if (!view) return '';
  const q = state.search.trim();
  const n = state.ticked.size;
  const ticks = n ? ` · ${tickedText(n, view.hiddenTicks)}` : '';
  if (q) return `${view.shown} match “${q}” · ${view.total} chats${ticks}`;
  const count = view.shown < view.total && (state.show !== 'all' || state.sources.length > 0) ? `${view.shown} of ${view.total}` : view.total;
  return `${count} chats${ticks}`;
}

// alone reads the drag, so that the page is not drawn again while the pointer moves
export const StatusText = ({ text }: { text: string }) => <span class="sst">{dragHint.value || text}</span>;
