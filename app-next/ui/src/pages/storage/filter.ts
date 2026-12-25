// The filters of the Storage page, over the rows of the last scan. Nothing here asks the host.
import type { StorageRow } from '../../bridge';

export const MB = 1024 * 1024;

export interface Filter {
  harness: string;
  minMb: number;
  idleDays: number;
  state: string;
  /** A profile name or CLI_ONLY; '' keeps every row. */
  profile: string;
  /** Where the session was made; none keeps every row. */
  sources: string[];
  search: string;
}

export const CLI_ONLY = 'CLI only';

export const noFilter: Filter = { harness: '', minMb: 0, idleDays: 0, state: '', profile: '', sources: [], search: '' };

/** The profiles a row belongs to; a row of none is CLI only. */
export const profilesOf = (r: StorageRow) => (r.profiles.length ? r.profiles : [CLI_ONLY]);

/** Every profile name the rows hold, sorted. */
export const profileOptions = (rows: StorageRow[]) =>
  [...new Set(rows.flatMap(profilesOf))].sort((a, b) => a.localeCompare(b, undefined, { sensitivity: 'base' }));

export const sourceOptions = (rows: StorageRow[]) => [...new Set(rows.map((r) => r.source))].sort((a, b) => a.localeCompare(b));

export const harnessName: Record<string, string> = { claude: 'Claude', codex: 'Codex', antigravity: 'Antigravity' };

/** The State cell, without "archived". `included`: "Include anyway" is on. */
export const stateText = (r: StorageRow, included: boolean) =>
  r.state === 'unreadable' ? 'Unreadable' : r.state !== 'recent' ? 'Idle' : included ? 'Recent (included)' : 'Recent';

/** What each column sorts by: the text of its cell, the number behind it for size and last active. */
export const sortValues = {
  title: (r: StorageRow) => r.title,
  harness: (r: StorageRow) => harnessName[r.harness] ?? r.harness,
  source: (r: StorageRow) => r.source,
  profiles: (r: StorageRow) => r.profiles.join(', ') || CLI_ONLY,
  size: (r: StorageRow) => r.bytes,
  active: (r: StorageRow) => r.lastActivity ?? 0,
  folder: (r: StorageRow) => r.folder || 'no folder',
  // the leading digit puts the archived ones after the others
  state: (r: StorageRow) => `${r.archived ? 1 : 0} ${stateText(r, false)}`,
};

/** The chat id of a storage key (harness:id.tag); a plain chat id is its own. */
export const chatId = (id: string) => (id.includes(':') ? id.slice(id.indexOf(':') + 1).split('.')[0] : id);

/** The harness choice. "orca" is no harness: it takes the chats of Orca's workers, whichever they run in. */
export const ofHarness = (key: string, harness: string, chosen: string, orca: Set<string>) =>
  !chosen || (chosen === 'orca' ? orca.has(chatId(key)) : harness === chosen);

/** The Orca row of "Storage by profile": its workers' chats and its worktrees; null without either. Bytes: null until measured. */
export function orcaProfileRow(rows: StorageRow[], orca: Set<string>, worktrees: { worktrees: number; bytes: number } | undefined) {
  const chats = rows.filter((r) => orca.has(chatId(r.key)));
  if (!chats.length && !worktrees?.worktrees) return null;
  return { sessions: chats.length, bytes: worktrees ? chats.reduce((sum, r) => sum + r.bytes, worktrees.bytes) : null };
}

export function matches(r: StorageRow, f: Filter, orca: Set<string> = new Set()) {
  const q = f.search.trim().toLowerCase();
  return (
    ofHarness(r.key, r.harness, f.harness, orca) &&
    (!f.profile || profilesOf(r).includes(f.profile)) &&
    (!f.sources.length || f.sources.includes(r.source)) &&
    r.bytes >= f.minMb * MB &&
    (!f.state || r.state === f.state) &&
    // a session with no time passes
    (!f.idleDays || !r.lastActivity || (Date.now() - r.lastActivity) / 86400000 >= f.idleDays) &&
    (!q || [r.title, r.folder, r.key].some((text) => text.toLowerCase().includes(q)))
  );
}
