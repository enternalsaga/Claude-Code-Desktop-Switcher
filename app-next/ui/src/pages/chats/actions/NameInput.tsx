// A row's title typed over (UI-36): Enter writes, Esc or leaving the box drops it.
import { useLayoutEffect, useRef, useState } from 'preact/hooks';
import { hideNotice, showNotice } from '../../../shell/store';
import { preview } from '../rename';
import { reasonText } from './reasons';
import { editing, failureOf, renameLater, reread, writeNames } from './renaming';

const tell = (text: string, action?: { label: string; run: () => void } | null) =>
  showNotice({ id: 'rename', kind: 'warn', text, action: action ?? undefined, dismiss: () => hideNotice('rename') });

export function NameInput({ harness, target }: NonNullable<typeof editing.value>) {
  const box = useRef<HTMLInputElement>(null);
  const [typed, setTyped] = useState(target.title);
  const [writing, setWriting] = useState(false);
  const close = () => (editing.value = null);
  // at commit: a key pressed right after F2 is already typed into the box
  useLayoutEffect(() => box.current!.select(), []);

  const write = async () => {
    const [row] = preview([target], { find: '', replace: '', prefix: '', suffix: '' }, typed);
    if (row.skip) return close();
    setWriting(true);
    hideNotice('rename');
    try {
      const items = [{ profileId: target.profileId, chatId: target.chatId, title: row.next }];
      const results = await writeNames(harness, items);
      const [result] = results;
      if (result.status !== 'done' && result.reason !== 'unchanged') {
        const later = renameLater(harness, items, results);
        tell(`Not renamed: ${reasonText(result.reason)}`, later && { label: later.label, run: () => (hideNotice('rename'), void later.run()) });
      }
      reread(harness, [target]);
    } catch (e) {
      tell(failureOf(e));
    }
    close();
  };

  return (
    <input
      ref={box}
      type="text"
      class="rnin"
      aria-label={`New name of ${target.title}`}
      value={typed}
      readOnly={writing}
      onInput={(e) => setTyped(e.currentTarget.value)}
      // the box has gone already when Enter or Esc closed it
      onBlur={() => !writing && editing.peek()?.target === target && close()}
      onKeyDown={(e) => {
        if (e.key !== 'Enter' && e.key !== 'Escape') return;
        e.preventDefault();
        e.stopPropagation();
        if (writing) return;
        if (e.key === 'Enter') void write();
        else close();
      }}
    />
  );
}
