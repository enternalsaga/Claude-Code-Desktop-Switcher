// The Drive rows as the chat list draws chats: project groups, a chat under the chat that started it. Pure.
interface Placed {
  chatKey: string;
  parent: string | null;
  project: string;
}

export type TreeRowOf<T> = T & { id: string; depth: number; hasChildren: boolean };

export interface DriveGroup<T> {
  project: { key: string; name: string };
  /** How many chats the group has, filtered or not. */
  total: number;
  rows: TreeRowOf<T>[];
}

const nameOf = (project: string) => project.split(/[\\/]/).filter(Boolean).at(-1) ?? 'No folder';

/** Groups and siblings keep the order of <paramref name="all"/>. A chat is grouped by the project of its top chat. */
export function driveGroups<T extends Placed>(all: T[], keep: (row: T) => boolean = () => true): DriveGroup<T>[] {
  const byKey = new Map(all.map((r) => [r.chatKey, r]));
  // the chain of parents, nearest first; it ends where it would come round again
  const above = (row: T) => {
    const chain: T[] = [];
    const seen = new Set([row.chatKey]);
    for (let p = byKey.get(row.parent ?? ''); p && !seen.has(p.chatKey); p = byKey.get(p.parent ?? '')) {
      seen.add(p.chatKey);
      chain.push(p);
    }
    return chain;
  };

  const shown = all.filter(keep);
  const visible = new Set(shown.map((r) => r.chatKey));
  const tops: T[] = [];
  const children = new Map<string, T[]>();
  for (const row of shown) {
    const parent = above(row).find((p) => visible.has(p.chatKey));
    if (!parent) tops.push(row);
    else children.set(parent.chatKey, [...(children.get(parent.chatKey) ?? []), row]);
  }

  const projectOf = (row: T) => (above(row).at(-1) ?? row).project;
  const groups = new Map<string, DriveGroup<T>>();
  const drawn = new Set<string>();
  const draw = (group: DriveGroup<T>, row: T, depth: number) => {
    if (drawn.has(row.chatKey)) return;
    drawn.add(row.chatKey);
    const under = children.get(row.chatKey) ?? [];
    group.rows.push({ ...row, id: row.chatKey, depth, hasChildren: under.some((c) => !drawn.has(c.chatKey)) });
    for (const child of under) draw(group, child, depth + 1);
  };
  const groupOf = (key: string) => {
    let group = groups.get(key);
    if (!group) groups.set(key, (group = { project: { key, name: nameOf(key) }, total: 0, rows: [] }));
    return group;
  };
  for (const top of tops) draw(groupOf(projectOf(top)), top, 0);
  // chats that are each other's parent have no top one
  for (const row of shown) if (!drawn.has(row.chatKey)) draw(groupOf(row.project), row, 0);
  for (const row of all) {
    const group = groups.get(projectOf(row));
    if (group) group.total++;
  }
  return [...groups.values()];
}
