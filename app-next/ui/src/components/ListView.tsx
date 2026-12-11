// The ListView of the mockup: a sticky header and rows on one column template.
import type { ComponentChildren, JSX } from 'preact';
import { Icon } from './Icon';
import { minWidth } from './listWidth';

/** Which columns sort and how they are sorted now ("key:asc" | "key:desc" | none). */
export interface Sorting {
  /** One per column; undefined for a column that does not sort. */
  keys: (string | undefined)[];
  choice: string | null | undefined;
  onSort: (key: string) => void;
}

interface Props {
  label: string;
  /** grid-template-columns of the header and every row. */
  cols: string;
  /** One cell per column. */
  head: ComponentChildren[];
  children: ComponentChildren;
  id?: string;
  sort?: Sorting;
}

function Head({ cell, name, sort }: { cell: ComponentChildren; name?: string; sort?: Sorting }) {
  if (!name) return <span role="columnheader">{cell}</span>;
  const way = sort!.choice === `${name}:asc` ? 'ascending' : sort!.choice === `${name}:desc` ? 'descending' : undefined;
  return (
    <span role="columnheader" aria-sort={way}>
      <button type="button" class="sh" onClick={() => sort!.onSort(name)}>
        {cell}
        {way && <span class={way === 'ascending' ? 'sa up' : 'sa'} aria-hidden="true"><Icon name="chevD" small /></span>}
      </button>
    </span>
  );
}

export function ListView({ label, cols, head, children, id, sort }: Props) {
  return (
    <div class="lv" id={id} role="table" aria-label={label} style={{ '--cols': cols, '--minw': `${minWidth(cols)}px` }}>
      <div class="lh" role="row">
        {head.map((cell, i) => <Head cell={cell} name={sort?.keys[i]} sort={sort} />)}
      </div>
      {children}
    </div>
  );
}

/** One cell per child. */
export function Row({ class: className, cells, ...rest }: { class?: string; cells: ComponentChildren[] } & Omit<JSX.HTMLAttributes<HTMLDivElement>, 'class' | 'cells'>) {
  return (
    <div {...rest} class={`lr${className ? ` ${className}` : ''}`} role="row">
      {cells.map((cell) => <span role="cell">{cell}</span>)}
    </div>
  );
}
