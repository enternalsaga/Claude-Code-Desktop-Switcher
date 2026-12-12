import assert from 'node:assert/strict';
import { test } from 'node:test';
import { chatId, matches, noFilter, orcaProfileRow } from '../src/pages/storage/filter.ts';

const row = (key, harness, bytes) => ({ key, harness, bytes, title: key, folder: '', source: 'CLI', profiles: [], state: 'idle', lastActivity: null });
const rows = [row('claude:a.1', 'claude', 10), row('codex:b.2', 'codex', 100), row('claude:c.3', 'claude', 1000)];
const labels = new Set(['a', 'b']);
const shown = (harness) => rows.filter((r) => matches(r, { ...noFilter, harness }, labels)).map((r) => r.key);

test('the id of a chat is read from a storage key and from a plain id', () => {
  assert.equal(chatId('claude:a.1'), 'a');
  assert.equal(chatId('a'), 'a');
});

test('the Orca choice shows the chats of Orca workers, whatever their harness', () => {
  assert.deepEqual(shown('orca'), ['claude:a.1', 'codex:b.2']);
});

test('All and a harness keep showing them', () => {
  assert.deepEqual(shown(''), ['claude:a.1', 'codex:b.2', 'claude:c.3']);
  assert.deepEqual(shown('claude'), ['claude:a.1', 'claude:c.3']);
});

test('the Orca row of the profile table counts its chats and its worktrees', () => {
  assert.deepEqual(orcaProfileRow(rows, labels, { worktrees: 2, bytes: 5 }), { sessions: 2, bytes: 115 });
});

test('it has no size until the worktrees are measured, and no row without Orca', () => {
  assert.deepEqual(orcaProfileRow(rows, labels, undefined), { sessions: 2, bytes: null });
  assert.equal(orcaProfileRow(rows, new Set(), { worktrees: 0, bytes: 0 }), null);
  assert.equal(orcaProfileRow(rows, new Set(), undefined), null);
  assert.deepEqual(orcaProfileRow(rows, new Set(), { worktrees: 1, bytes: 7 }), { sessions: 0, bytes: 7 });
});
