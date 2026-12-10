// The To pane's tree as it will be after Apply: what is on disk there, plus a row for each chat staged or just copied to it,
// each at the place it will take.
import type { ChatProject, ChatRow, ChatsListResult } from '../../../bridge';
import { arrange } from '../../../components/treeDrag/tree';
import { copied, staged } from '../actions/staging';
import { profileOf } from '../actions/targets';
import { stateOf } from '../store';

export interface ToPane {
  profile: string;
  data: ChatsListResult;
}

/** The same folder in the other profile: by its key, else by its name. */
export const sameProject = (projects: ChatProject[], like: ChatProject) =>
  projects.find((p) => p.key === like.key) ?? projects.find((p) => p.name === like.name);

export function toPane(profile: string, data: ChatsListResult): ToPane {
  const coming = [
    ...staged.value.moves.filter((m) => m.to === profile).map((m) => ({ id: m.id, from: m.from })),
    ...staged.value.transfers.filter((t) => profileOf(profile)?.key === t.to).map((t) => ({ id: t.id, from: t.from })),
    ...Object.entries(copied.value)
      .filter(([, to]) => to === profile)
      .map(([key]) => ({ from: key.split('|')[0], id: key.split('|')[1] })),
  ];
  const chats: ChatRow[] = [...data.chats];
  const projects = [...data.projects];
  for (const { id, from } of coming) {
    const source = stateOf(from).data;
    const row = source?.chats.find((c) => c.id === id);
    if (!row || chats.some((c) => c.id === id)) continue;
    const like = source!.projects.find((p) => p.key === row.project)!;
    let at = projects.findIndex((p) => p === sameProject(projects, like));
    if (at < 0) at = projects.push({ ...like, count: 0 }) - 1;
    projects[at] = { ...projects[at], count: projects[at].count + 1 };
    const older = chats.findIndex((c) => c.depth === 0 && (c.activity ?? 0) < (row.activity ?? 0));
    chats.splice(older < 0 ? chats.length : older, 0, { ...row, depth: 0, hasChildren: false, project: projects[at].key });
  }
  const parents = new Map([
    ...staged.value.moves.filter((m) => m.to === profile && m.under).map((m) => [m.id, m.under!.id] as const),
    ...staged.value.parents.filter((p) => p.profileId === profile).map((p) => [p.id, p.parentId] as const),
  ]);
  return { profile, data: { ...data, projects, chats: arrange(chats, parents) } };
}
