// Moving a chat to a profile of any app: what the host will do for a pair of apps, in words, and the names of the profiles.
// A list is known by its chats id: the profile id for Claude, the shell key (harness|id) for another.
import { harnesses, profiles, type Harness, type ShellProfile } from '../../../shell/store';

export const profileOf = (list: string) => {
  const key = list.includes('|') ? list : `claude|${list}`;
  return profiles.value.find((p) => p.key === key);
};

export const idsOf = (list: string): { harness: Harness; id: string } => {
  const [harness, id] = list.includes('|') ? (list.split('|') as [Harness, string]) : (['claude', list] as const);
  return { harness, id };
};

export const profileName = (list: string) => {
  const { harness, id } = idsOf(list);
  return `${harnesses.find((h) => h.id === harness)!.label} · ${profileOf(list)?.name ?? id}`;
};

/** The harness as the host names it. */
export const coreName = (harness: Harness) => (harness === 'agy' ? 'antigravity' : harness);
export const uiName = (harness: string): Harness => (harness === 'antigravity' ? 'agy' : (harness as Harness));

/** The apps a chat can be moved out of. */
export const movable = (harness: Harness) => harness === 'claude' || harness === 'codex';

export type Mode = 'native' | 'codex-import' | 'handoff';

export const modeOf = (from: Harness, to: Harness): Mode =>
  from === to ? 'native' : from === 'claude' && to === 'codex' ? 'codex-import' : 'handoff';

export const modeWord: Record<Mode, string> = { native: 'Native copy', 'codex-import': 'Import through Codex', handoff: 'Handoff' };

/** Get-HarnessMoveHint. */
export function hintOf(from: ShellProfile, to: ShellProfile): string {
  const mode = modeOf(from.harness, to.harness);
  const name = profileName(to.key);
  if (mode === 'native') return `Native copy: the chat keeps its history and is copied into ${name}, where it can be resumed.`;
  if (mode === 'codex-import') return `Codex's own importer turns the Claude chat into a Codex chat in ${name}.`;
  return `Handoff: a new chat starts in ${name} from the transcript; the opening prompt is copied to the clipboard.`;
}

/** Why `count` chats cannot be moved there at once; undefined when they can. */
export const whyNot = (from: ShellProfile, to: ShellProfile, count: number) =>
  count > 1 && modeOf(from.harness, to.harness) === 'handoff' ? 'A handoff moves one chat at a time' : undefined;
