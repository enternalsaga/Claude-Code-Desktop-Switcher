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

export const sortValues = { title: (r: StorageRow) => r.title, source: (r: StorageRow) => r.source, active: (r: StorageRow) => r.lastActivity ?? 0 };

export function matches(r: StorageRow, f: Filter) {
  const q = f.search.trim().toLowerCase();
  return (
    (!f.harness || r.harness === f.harness) &&
    (!f.profile || profilesOf(r).includes(f.profile)) &&
    (!f.sources.length || f.sources.includes(r.source)) &&
    r.bytes >= f.minMb * MB &&
    (!f.state || r.state === f.state) &&
    // a session with no time passes
    (!f.idleDays || !r.lastActivity || (Date.now() - r.lastActivity) / 86400000 >= f.idleDays) &&
    (!q || [r.title, r.folder, r.key].some((text) => text.toLowerCase().includes(q)))
  );
}
