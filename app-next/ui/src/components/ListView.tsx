// The ListView of the mockup: a sticky header and rows on one column template.
import type { ComponentChildren, JSX } from 'preact';

interface Props {
  label: string;
  /** grid-template-columns of the header and every row. */
  cols: string;
  /** One cell per column. */
  head: ComponentChildren[];
  children: ComponentChildren;
  id?: string;
}

export function ListView({ label, cols, head, children, id }: Props) {
  return (
    <div class="lv" id={id} role="table" aria-label={label} style={{ '--cols': cols }}>
      <div class="lh" role="row">
        {head.map((cell) => <span role="columnheader">{cell}</span>)}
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
