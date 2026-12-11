// Renaming chats (UI-36): what the rule makes of a title, and which ticks may be renamed together. Pure.
import type { Harness } from './all';

export interface RenameTarget {
  /** "" for a command-line chat, whose chatId is its session id. */
  profileId: string;
  chatId: string;
  title: string;
}

export interface Rule {
  find: string;
  replace: string;
  prefix: string;
  suffix: string;
}

export const renamed = (title: string, { find, replace, prefix, suffix }: Rule) =>
  // split and join: neither the text looked for nor the replacement is a pattern
  (prefix + (find ? title.split(find).join(replace) : title) + suffix).trim();

/** Each row with its new title, or why it is left alone. <paramref name="typed"/> is the name typed for a single row. */
export const preview = (targets: RenameTarget[], rule: Rule, typed?: string) =>
  targets.map((target) => {
    const next = typed === undefined ? renamed(target.title, rule) : typed.trim();
    return { target, next, skip: !next ? ('Empty' as const) : next === target.title ? ('Unchanged' as const) : ('' as const) };
  });

/** Why these ticks cannot be renamed, or "". */
export function renameBlock(harness: Harness, targets: RenameTarget[]): string {
  if (harness === 'agy') return 'Rename it in Antigravity';
  if (!targets.length) return 'Tick a chat first';
  if (new Set(targets.map((t) => t.profileId)).size < 2) return '';
  // only Claude has command-line chats in its lists
  return harness === 'claude' ? 'Tick chats of one profile, or only command-line chats' : 'Tick chats of one profile';
}

/** The rows F2 renames: the highlighted ones, else the focused one. Ticks are the command bar's. */
export const f2Targets = (highlighted: string[], focused: string | undefined) => (highlighted.length ? highlighted : focused ? [focused] : []);
