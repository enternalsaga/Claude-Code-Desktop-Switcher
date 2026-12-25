// What the list shows of what was read: the Show filter AND the project filter AND the search.
import type { ChatProject, ChatRow, ChatsListResult } from '../../bridge';
import { showsChat, type MarkOf, type Show } from './driveStatus';
import { needsMove } from './transfer/compare';

export interface Group {
  project: ChatProject;
  rows: ChatRow[];
}

export interface View {
  groups: Group[];
  shown: number;
  total: number;
  /** Ticked chats the filter keeps out of the list. */
  hiddenTicks: number;
}

/** UI-62: the `also` of "Show: Needs move". `there` is the target's list in the Transfer view; without it the filter says nothing. */
export function needsMoveIn(show: Show, there?: ChatRow[]): ((c: ChatRow) => boolean) | undefined {
  if (show !== 'move' || !there) return undefined;
  const twins = new Map(there.map((c) => [c.id, c]));
  return (c) => needsMove(c, twins.get(c.id));
}

export function viewOf(data: ChatsListResult, projects: string[], search: string, ticked: Set<string>, show: Show = 'all', markOf?: MarkOf, also: (c: ChatRow) => boolean = () => true): View {
  const q = search.trim().toLowerCase();
  const chosen = new Set(projects);
  // the Show filter says nothing while Drive has not been read
  const keep = (c: ChatRow) =>
    also(c) && (!chosen.size || chosen.has(c.project)) && (!q || c.title.toLowerCase().includes(q)) && (!markOf || showsChat(show, markOf(c.id)!));
  const byProject = new Map<string, ChatRow[]>();
  for (const chat of data.chats.filter(keep)) {
    const rows = byProject.get(chat.project);
    if (rows) rows.push(chat);
    else byProject.set(chat.project, [chat]);
  }
  const groups = data.projects.filter((p) => byProject.has(p.key)).map((project) => ({ project, rows: byProject.get(project.key)! }));
  const shown = groups.reduce((sum, g) => sum + g.rows.length, 0);
  const hiddenTicks = data.chats.filter((c) => ticked.has(c.id) && !keep(c)).length;
  return { groups, shown, total: data.chats.length, hiddenTicks };
}
