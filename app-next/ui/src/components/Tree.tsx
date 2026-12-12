// The tree of the mockup: collapsible groups inside a ListView, and children indented under their parent.
import type { ComponentChildren } from 'preact';
import { Icon } from './Icon';

export interface TreeNode<T> {
  item: T;
  depth: number;
  hasChildren: boolean;
}

/** Parents before their children, each level in the order given. An item whose parent is not among them is a top one. */
export function treeOrder<T>(items: T[], id: (item: T) => string, parent: (item: T) => string | null): TreeNode<T>[] {
  const ids = new Set(items.map(id));
  const children = new Map<string | null, T[]>();
  for (const item of items) {
    const p = parent(item);
    const key = p !== null && ids.has(p) ? p : null;
    children.set(key, [...(children.get(key) ?? []), item]);
  }
  const out: TreeNode<T>[] = [];
  const walk = (key: string | null, depth: number) => {
    for (const item of children.get(key) ?? []) {
      out.push({ item, depth, hasChildren: children.has(id(item)) });
      walk(id(item), depth + 1);
    }
  };
  walk(null, 0);
  return out;
}

/** The rows left when the chats in `closed` are folded: a closed row stays, everything under it goes. */
export function unfold<T extends { id: string; depth: number }>(rows: T[], closed: Set<string>): T[] {
  let under = Infinity;
  return rows.filter((row) => {
    if (row.depth > under) return false;
    under = closed.has(row.id) ? row.depth : Infinity;
    return true;
  });
}

interface GroupProps {
  name: string;
  /** Shown in brackets, e.g. "212" or "3 of 212". */
  count: string | number;
  note?: string;
  /** A button at the right of the band, beside the group's own toggle (not inside it). */
  action?: { label: string; onSelect: () => void };
  /** Without the folder icon: the group of the chats that have no folder. */
  plain?: boolean;
  /** The folder of the group, for a drag that drops chats on its header. */
  folder?: string;
  open: boolean;
  onToggle: () => void;
  children: ComponentChildren;
}

export function TreeGroup({ name, count, note, action, plain, folder, open, onToggle, children }: GroupProps) {
  const band = (
    <button type="button" class="lg" data-folder={folder} data-name={name} aria-expanded={open} onClick={onToggle}>
      <Icon name={open ? 'chevD' : 'chevR'} />
      {!plain && <Icon name="folder" />}
      <span>{name}</span>
      <span class="ct">({count})</span>
      {note && <span class="nf">{note}</span>}
    </button>
  );
  return (
    <>
      {action ? (
        <div class="lgw">
          {band}
          <button type="button" class="btn lga" onClick={action.onSelect}>
            {action.label}
          </button>
        </div>
      ) : band}
      {open && children}
    </>
  );
}

/** The title cell of a tree row. With `onToggle` the chevron folds what is under the row. */
export function TreeTitle({ node, open = true, onToggle, children }: { node: { depth: number; hasChildren: boolean }; open?: boolean; onToggle?: () => void; children: ComponentChildren }) {
  return (
    <span class="ttl" style={{ paddingLeft: 6 + node.depth * 18 }}>
      {!node.hasChildren ? <span class="tsp" /> : onToggle
        ? <button type="button" class="tw" aria-expanded={open} aria-label={open ? 'Hide the chats under it' : 'Show the chats under it'} onClick={onToggle}><Icon name={open ? 'chevD' : 'chevR'} /></button>
        : <span class="tw"><Icon name="chevD" /></span>}
      <span class="tn" title={typeof children === 'string' ? children : undefined}>{children}</span>
    </span>
  );
}
