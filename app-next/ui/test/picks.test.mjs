// Run by "npm test" (node --test, which strips the types of the .ts it imports).
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { isTicked } from '../src/dialogs/missing/picks.ts';

const rows = [
  { path: 'thread', harness: 'codex', reason: 'no-thread-row', fixable: true },
  { path: 'index', harness: 'codex', reason: 'not-in-session-index', fixable: true },
  { path: 'claude', harness: 'claude', reason: 'no-record', fixable: true },
  { path: 'stuck', harness: 'claude', reason: 'listed-in-other-profile', fixable: false },
];
const picked = (...clicked) => rows.filter((c) => isTicked(c, new Set(clicked))).map((c) => c.path);

test('a Codex row starts ticked only when Codex does not list it; Claude rows when they can be repaired', () => {
  assert.deepEqual(picked(), ['thread', 'claude']);
});

test('a click turns a row the other way round, and never ticks one that cannot be repaired', () => {
  assert.deepEqual(picked('index'), ['thread', 'index', 'claude']);
  assert.deepEqual(picked('thread', 'stuck'), ['claude']);
});
