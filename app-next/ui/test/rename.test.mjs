import { test } from 'node:test';
import assert from 'node:assert/strict';
import { f2Targets, preview, renameBlock, renamed } from '../src/pages/chats/rename.ts';

const rule = (change) => ({ find: '', replace: '', prefix: '', suffix: '', ...change });
const row = (chatId, title, profileId = 'work') => ({ profileId, chatId, title });

test('find and replace takes every match as plain text, then prefix and suffix go around', () => {
  assert.equal(renamed('a.b a.b', rule({ find: 'a.b', replace: '$&' })), '$& $&');
  assert.equal(renamed('Fix the build', rule({ prefix: 'UI-36 ', suffix: ' (done) ' })), 'UI-36 Fix the build (done)');
  assert.equal(renamed('Fix', rule({ replace: 'x' })), 'Fix');
});

test('an empty or unchanged result is skipped and says so', () => {
  const rows = preview([row('1', 'old one'), row('2', 'other'), row('3', 'old')], rule({ find: 'old', replace: '' }));
  assert.deepEqual(rows.map((r) => [r.next, r.skip]), [['one', ''], ['other', 'Unchanged'], ['', 'Empty']]);
});

test('one row takes a typed name', () => {
  assert.deepEqual(preview([row('1', 'old')], rule({}), '  new name ').map((r) => [r.next, r.skip]), [['new name', '']]);
  assert.deepEqual(preview([row('1', 'old')], rule({}), 'old')[0].skip, 'Unchanged');
});

test('Claude renames the ticks of one profile, or only command-line chats', () => {
  const mixed = 'Tick chats of one profile, or only command-line chats';
  assert.equal(renameBlock('claude', [row('1', 'a'), row('2', 'b')]), '');
  assert.equal(renameBlock('claude', [row('1', 'a', ''), row('2', 'b', '')]), '');
  assert.equal(renameBlock('claude', [row('1', 'a'), row('2', 'b', '')]), mixed);
  assert.equal(renameBlock('claude', [row('1', 'a'), row('2', 'b', 'Default')]), mixed);
  assert.equal(renameBlock('claude', []), 'Tick a chat first');
});

test('Codex renames the ticks of one profile; Antigravity says where to rename instead', () => {
  assert.equal(renameBlock('codex', [row('1', 'a'), row('2', 'b')]), '');
  assert.equal(renameBlock('codex', [row('1', 'a'), row('2', 'b', 'two')]), 'Tick chats of one profile');
  assert.equal(renameBlock('agy', []), 'Rename it in Antigravity');
});

test('F2 takes the highlighted rows, else the focused one; never the ticks', () => {
  assert.deepEqual(f2Targets(['b'], 'a'), ['b']);
  assert.deepEqual(f2Targets(['a', 'b'], 'c'), ['a', 'b']);
  assert.deepEqual(f2Targets([], 'c'), ['c']);
  assert.deepEqual(f2Targets([], undefined), []);
});
