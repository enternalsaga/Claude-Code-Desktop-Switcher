// The sort of the chat tables (UI-16). Pure: it orders the rows already read. A choice is "key:asc" or "key:desc"; none is the
// order the rows came in, newest first.
/** A value that is not known yet (a size) sorts last, whichever way. */
export type Values<T> = Partial<Record<string, (row: T) => string | number | undefined>>;

export interface Sort {
  key: string;
  desc: boolean;
}

export function parseSort(choice: string | null | undefined): Sort | undefined {
  const [, key, way] = /^(title|active|there|drive|mirror|size|profile|source|harness|profiles|folder|state):(asc|desc)$/.exec(choice ?? '') ?? [];
  return key ? { key, desc: way === 'desc' } : undefined;
}

/** What a click on a column does: ascending, descending, back to the default. */
export function cycle(choice: string | null | undefined, key: string): string | undefined {
  const now = parseSort(choice);
  if (now?.key !== key) return `${key}:asc`;
  return now.desc ? undefined : `${key}:desc`;
}

const words = new Intl.Collator(undefined, { sensitivity: 'base', numeric: true });
const compare = (a: string | number, b: string | number) => (typeof a === 'number' ? a - (b as number) : words.compare(a, b as string));
const ranked = (a: string | number | undefined, b: string | number | undefined, way: number) =>
  a === undefined || b === undefined ? Number(a === undefined) - Number(b === undefined) : compare(a, b) * way;

/** A table without a tree. Ties stay as they were. */
export function sortBy<T>(rows: T[], choice: string | null | undefined, values: Values<T>): T[] {
  const sort = parseSort(choice);
  const value = sort && values[sort.key];
  if (!value) return rows;
  return [...rows].sort((a, b) => ranked(value(a), value(b), sort.desc ? -1 : 1));
}

interface TreeRow {
  id: string;
  depth: number;
  activity: number | null;
}

// rows come parents first with their depth: each one's chain of parents, nearest last
function chains(rows: TreeRow[]) {
  const all = new Map<string, string[]>();
  const above: string[] = [];
  for (const row of rows) {
    above.length = Math.min(above.length, row.depth);
    all.set(row.id, [...above]);
    above[row.depth] = row.id;
  }
  return all;
}

/**
 * Rows sort inside their project group, children under their parent among their siblings; the groups follow the same key
 * (title: the project name; active: the newest chat; else: the first row). Ties are newest first either way. `all` is the
 * whole tree: with it a row whose parent is filtered out goes under its nearest shown ancestor, or stands on its own.
 */
export function sortGroups<T extends TreeRow, G extends { project: { name: string }; rows: T[] }>(
  groups: G[], choice: string | null | undefined, values: Values<T>, all?: TreeRow[],
): G[] {
  const sort = parseSort(choice);
  const value = sort && values[sort.key];
  if (!value) return groups;
  const way = sort.desc ? -1 : 1;
  const above = chains(all ?? groups.flatMap((g) => g.rows));
  const newer = (a: T, b: T) => (b.activity ?? 0) - (a.activity ?? 0);
  const order = (a: T, b: T) => ranked(value(a), value(b), way) || newer(a, b);

  const sorted = groups.map((group) => {
    const shown = new Set(group.rows.map((r) => r.id));
    const children = new Map<string, T[]>();
    for (const row of group.rows) {
      const parent = [...(above.get(row.id) ?? [])].reverse().find((id) => shown.has(id)) ?? '';
      const siblings = children.get(parent);
      if (siblings) siblings.push(row);
      else children.set(parent, [row]);
    }
    const rows: T[] = [];
    const walk = (parent: string) => {
      for (const row of children.get(parent)?.sort(order) ?? []) {
        rows.push(row);
        walk(row.id);
      }
    };
    walk('');
    const newest = group.rows.reduce((max, r) => Math.max(max, r.activity ?? 0), 0);
    // a group whose rows have no time on this side (UI-63: only chats of the target) sorts last either way
    const key = sort.key === 'title' ? group.project.name : sort.key !== 'active' ? value(rows[0]) : rows.some((r) => value(r) !== undefined) ? newest : undefined;
    return { group: { ...group, rows }, key, newest };
  });
  return sorted.sort((a, b) => ranked(a.key, b.key, way) || b.newest - a.newest).map((s) => s.group);
}
