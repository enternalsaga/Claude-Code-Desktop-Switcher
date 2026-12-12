import type { OrcaVerdict } from '../../generated/contracts';

/** What Orca says of a worktree (UI-51C): from this view's preview, else from its newest cleanup run, else nothing. */
export function orcaVerdict(path: string, preview: OrcaVerdict[] | undefined, report: OrcaVerdict[] | undefined) {
  const folder = (p: string) => p.replace(/\\+$/, '').toLowerCase();
  const own = folder(path);
  const found = (rows: OrcaVerdict[] | undefined) => rows?.find((row) => folder(row.path) === own)?.verdict;
  return found(preview) || found(report) || '–';
}
