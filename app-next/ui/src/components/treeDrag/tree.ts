// The tree behind the gestures: rows come parents first with their depth, as the list draws them.
import { treeOrder } from '../Tree';

export interface TreeRow {
  id: string;
  depth: number;
  hasChildren: boolean;
  project: string;
  activity: number | null;
}

/** The chain of a row, top level first and the row itself last. */
export function chainOf<T extends TreeRow>(rows: T[], id: string): T[] {
  const chain: T[] = [];
  let depth = Infinity;
  for (let i = rows.findIndex((r) => r.id === id); i >= 0 && depth > 0; i--)
    if (rows[i].depth < depth) {
      depth = rows[i].depth;
      chain.unshift(rows[i]);
    }
  return chain;
}

export const parentOf = <T extends TreeRow>(rows: T[], id: string) => chainOf(rows, id).at(-2)?.id ?? '';

/**
 * The rows as they will be after the re-parents (chat -> parent, "" for top level). Children stay sorted by last activity and
 * go to their parent's project group. A re-parent that would make a loop is left out.
 */
export function arrange<T extends TreeRow>(rows: T[], moves: Map<string, string>): T[] {
  if (!moves.size) return rows;
  const byId = new Map(rows.map((r) => [r.id, r]));
  const parents = new Map<string, string>();
  const above: string[] = [];
  for (const row of rows) {
    parents.set(row.id, above[row.depth - 1] ?? '');
    above.length = row.depth;
    above.push(row.id);
  }
  const moved: T[] = [];
  for (const [id, parent] of moves) {
    if (!byId.has(id) || (parent && !byId.has(parent))) continue;
    let up = parent;
    while (up && up !== id) up = parents.get(up) ?? '';
    if (up === id || parents.get(id) === parent) continue;
    parents.set(id, parent);
    moved.push(byId.get(id)!);
  }
  const order = rows.filter((r) => !moved.includes(r));
  for (const row of moved) {
    const at = order.findIndex((r) => (r.activity ?? 0) < (row.activity ?? 0));
    order.splice(at < 0 ? order.length : at, 0, row);
  }
  const project = new Map<string, string>();
  return treeOrder(order, (r) => r.id, (r) => parents.get(r.id) || null).map(({ item, depth, hasChildren }) => {
    const group = depth ? project.get(parents.get(item.id)!)! : item.project;
    project.set(item.id, group);
    return { ...item, depth, hasChildren, project: group };
  });
}
