// UI-63: the Transfer view of two Claude profiles as one table. A chat of both is one row, paired by id; the groups and the
// tree are the source's, and a chat only the target has sits in them.
import type { ChatProject, ChatRow, ChatsListResult } from '../../../bridge';
import { treeOrder } from '../../../components/Tree';
import { selected, type ShellProfile } from '../../../shell/store';
import type { MarkOf, Show } from '../driveStatus';
import { chatsId, stateOf, update } from '../store';
import { needsMoveIn, viewOf, type View } from '../view';

/** A row of the merged table. `only`: the source does not have the chat; its own time and `when` are blank. */
export interface PairRow extends ChatRow {
  there?: ChatRow;
  only?: boolean;
}

/** A list of chats whose rows are the table's. */
export type TableData = Omit<ChatsListResult, 'chats'> & { chats: PairRow[] };

/** What the Transfer view draws for a pair: `id` and `name` are the target's, `there` its list once read. */
export interface Pair {
  id: string;
  name: string;
  there?: ChatsListResult;
  data: TableData;
  /** Unset until the source's list is read. */
  view?: View;
}

export const claudePair = (from: string, to: string) => !`${from}${to}`.includes('|');

const time = (row: PairRow) => (row.only ? row.there!.activity : row.activity) ?? 0;

/** The source's tree with each twin, plus the chats only the target has. Neither input is changed. */
export function pairData(here: ChatsListResult, there?: ChatsListResult): TableData {
  if (!there) return here;
  const twins = new Map(there.chats.map((c) => [c.id, c]));
  // the same folder is one group: by its whole path, whatever its case, never by name
  const lower = (key: string) => key.toLowerCase();
  const keys = new Map(here.projects.map((p) => [lower(p.key), p.key]));
  const rows = new Map<string, PairRow>(here.chats.map((c) => [c.id, { ...c, there: twins.get(c.id) }]));
  const only: PairRow[] = there.chats
    .filter((c) => !rows.has(c.id))
    .map((c) => ({ ...c, activity: null, when: '—', project: keys.get(lower(c.project)) ?? c.project, there: c, only: true }));
  for (const row of only) rows.set(row.id, row);

  // the source's rows stay under the parent they are drawn under; the others go under theirs when it is in the table
  const parents = new Map<string, string | null>();
  const above: string[] = [];
  for (const row of here.chats) {
    parents.set(row.id, above[row.depth - 1] ?? null);
    above.length = row.depth;
    above.push(row.id);
  }
  for (const row of only) parents.set(row.id, rows.has(row.parentId) ? row.parentId : null);

  const siblings = new Map<string | null, PairRow[]>();
  const among = (id: string) => {
    const parent = parents.get(id)!;
    const list = siblings.get(parent);
    if (list) return list;
    const made: PairRow[] = [];
    siblings.set(parent, made);
    return made;
  };
  for (const row of here.chats) among(row.id).push(rows.get(row.id)!);
  for (const row of only) {
    const list = among(row.id);
    // the top rows come group by group, so their times fall within a project only; children follow their parent's group
    const top = parents.get(row.id) === null;
    const older = list.findIndex((other) => (!top || other.project === row.project) && time(other) < time(row));
    list.splice(older < 0 ? list.length : older, 0, row);
  }

  const counts = new Map<string, number>();
  const group = new Map<string, string>();
  const chats = treeOrder([...siblings.values()].flat(), (r) => r.id, (r) => parents.get(r.id)!).map(({ item, depth, hasChildren }) => {
    const project = depth ? group.get(parents.get(item.id)!)! : item.project;
    group.set(item.id, project);
    counts.set(project, (counts.get(project) ?? 0) + 1);
    return { ...item, depth, hasChildren, project };
  });

  // the groups only the target has come after the source's, in the target's order
  const added: ChatProject[] = there.projects.filter((p) => !keys.has(lower(p.key)) && counts.has(p.key));
  const projects = [...here.projects, ...added].map((p) => ({ ...p, count: counts.get(p.key) ?? 0 }));
  return { ...here, projects, chats };
}

/** The table's view: the source's filters. Only "All" shows the chats the source does not have. */
export function pairView(data: TableData, there: ChatsListResult | undefined, projects: string[], search: string, ticked: Set<string>, show: Show, markOf?: MarkOf): View {
  const need = needsMoveIn(show, there?.chats);
  // a Drive filter counts as "All" while Drive is unread, as the toolbar shows it
  const all = !need && (!markOf || show === 'all');
  // a tick is the source's: an id it does not have cannot be a hidden one
  const own = new Set(data.chats.filter((c) => !c.only && ticked.has(c.id)).map((c) => c.id));
  return viewOf(data, projects, search, own, show, markOf, (c) => ((c as PairRow).only ? all : need?.(c) ?? true));
}

/** ⇄: the target becomes the source, with the same filters on screen. The ticks of each profile stay its own. */
export function swapSides(from: ShellProfile, to: ShellProfile) {
  const state = stateOf(chatsId(from));
  const theirs = stateOf(chatsId(to)).data?.projects;
  const projects = theirs ? state.projects.flatMap((key) => theirs.find((p) => p.key.toLowerCase() === key.toLowerCase())?.key ?? []) : state.projects;
  update(chatsId(to), { target: from.key, show: state.show, search: state.search, projects });
  selected.value = to.key;
}
