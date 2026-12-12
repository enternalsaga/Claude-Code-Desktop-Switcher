import type { OrcaToggles, OrcaVerdict } from '../../generated/contracts';

/** UI-51D: a line for each of Orca's "delete transcripts with workspace" settings that is on, or that cannot be told. */
export function toggleWarnings(toggles: OrcaToggles) {
  return [[toggles.agentTranscripts, 'deleteAgentTranscriptsWithWorkspace'], [toggles.orcaChats, 'deleteOrcaChatsWithWorkspace']]
    .filter(([on]) => on !== false)
    .map(([on, name]) => on
      ? `Orca deletes transcripts for good when it removes a workspace (${name}).`
      : `Whether Orca deletes transcripts when it removes a workspace is unknown (${name}).`);
}

/** What Orca says of a worktree (UI-51C): from this view's preview, else from its newest cleanup run, else nothing. */
export function orcaVerdict(path: string, preview: OrcaVerdict[] | undefined, report: OrcaVerdict[] | undefined) {
  const folder = (p: string) => p.replace(/\\+$/, '').toLowerCase();
  const own = folder(path);
  const found = (rows: OrcaVerdict[] | undefined) => rows?.find((row) => folder(row.path) === own)?.verdict;
  return found(preview) || found(report) || '–';
}
