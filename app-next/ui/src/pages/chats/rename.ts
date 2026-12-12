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

/** The rows a key acts on: the highlighted ones; else the ticked ones, when the focused row is one of them; else the focused
 * one. F2 passes no ticks: they are the command bar's. */
export const pickedRows = (highlighted: string[], ticked: string[], focused: string | undefined) =>
  highlighted.length ? highlighted : !focused ? [] : ticked.includes(focused) ? ticked : [focused];

type Clicked = { closest?: (selectors: string) => unknown; matches?: (selectors: string) => boolean };

/** A double-click renames from the title's cell only, never from a box or the chevron in it. */
export const onTitle = (target: Clicked) => !!target.closest?.('.ttl') && !target.closest?.('input,button,a,.tw');

/** F2 and Del are not a list's while typing, under a dialog or menu, on a sidebar profile (there they mean the profile) or
 * in the To pane. */
export const keyIgnored = (target: Clicked, overlay: boolean) =>
  overlay || !!target.matches?.('input:not([type=checkbox]),select,textarea') || !!target.closest?.('.pr') || !!target.closest?.('#to');
