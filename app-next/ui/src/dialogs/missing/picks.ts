// Which rows start ticked. A Codex rollout that is only absent from the old session_index.jsonl is already listed by Codex,
// so of its rows only the ones it does not list are ticked for the user.
import type { MissingChat } from '../../bridge';

export const startsTicked = (c: MissingChat) => c.fixable && (c.harness !== 'codex' || c.reason === 'no-thread-row');

/** <paramref name="flipped"/> holds the paths the user clicked: each one is the other way round from how it started. */
export const isTicked = (c: MissingChat, flipped: ReadonlySet<string>) => c.fixable && startsTicked(c) !== flipped.has(c.path);
