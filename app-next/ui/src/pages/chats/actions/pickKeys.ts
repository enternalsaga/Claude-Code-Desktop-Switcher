// F2 and Del on the picked rows of a list (UI-55). Which rows and when not are rename.ts's, pure.
import { useEffect } from 'preact/hooks';
import { lit } from '../../../components/selection';
import { keyIgnored, pickedRows } from '../rename';

export function useRowKey(key: 'F2' | 'Delete', list: string, ticked: ReadonlySet<string>, act: (rows: string[]) => void) {
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (e.key !== key || e.defaultPrevented || keyIgnored(e.target as Element, !!document.querySelector('dialog[open],[role=menu]'))) return;
      const rows = [...document.querySelectorAll<HTMLElement>(`#${list} [data-sel]`)].map((r) => r.dataset.sel!);
      const focused = (document.activeElement?.closest(`#${list} [data-sel]`) as HTMLElement | null)?.dataset.sel;
      const picked = pickedRows(rows.filter((id) => lit(list, id)), rows.filter((id) => ticked.has(id)), focused);
      if (!picked.length) return;
      e.preventDefault();
      act(picked);
    };
    addEventListener('keydown', onKey);
    return () => removeEventListener('keydown', onKey);
  });
}
