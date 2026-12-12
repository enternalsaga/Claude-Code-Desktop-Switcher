import { test } from 'node:test';
import assert from 'node:assert/strict';
import { fileURLToPath } from 'node:url';
import { createServer } from 'vite';
import { select } from '../src/components/selection.ts';
import { keyIgnored, onTitle, pickedRows, preview, renameBlock, renamed } from '../src/pages/chats/rename.ts';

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

test('a key takes the highlighted rows, else the ticked ones with the focused row among them, else the focused one', () => {
  assert.deepEqual(pickedRows(['b'], ['a', 'c'], 'a'), ['b']);
  assert.deepEqual(pickedRows(['a', 'b'], [], 'c'), ['a', 'b']);
  assert.deepEqual(pickedRows([], ['a', 'c'], 'c'), ['a', 'c']);
  assert.deepEqual(pickedRows([], ['a', 'c'], 'b'), ['b']);
  assert.deepEqual(pickedRows([], ['a', 'c'], undefined), []);
});

test('a double-click renames from the title only, not from a box, the chevron or another cell', () => {
  // the element clicked, as the list of what it sits in
  const at = (...around) => ({ closest: (selectors) => (selectors.split(',').some((s) => around.includes(s)) ? {} : null) });
  assert.equal(onTitle(at('.ttl')), true);
  assert.equal(onTitle(at('.ttl', 'input')), false);
  assert.equal(onTitle(at('.ttl', 'button')), false);
  assert.equal(onTitle(at('.ttl', '.tw')), false);
  assert.equal(onTitle(at()), false);
});

test('F2 and Del are not the list\'s while typing, under a dialog or menu, on a sidebar profile or in the To pane', () => {
  const at = ({ around = '', typing = false } = {}) => ({ closest: (s) => (s === around ? {} : null), matches: () => typing });
  assert.equal(keyIgnored(at(), false), false);
  assert.equal(keyIgnored(at(), true), true);
  assert.equal(keyIgnored(at({ typing: true }), false), true);
  assert.equal(keyIgnored(at({ around: '.pr' }), false), true);
  assert.equal(keyIgnored(at({ around: '#to' }), false), true);
  assert.equal(keyIgnored({}, false), false);
});

test('F2 after a click renames the clicked row', () => {
  const clicked = select(['a', 'b', 'c'], new Set(['a']), 'a', 'b', { ctrl: false, shift: false });
  assert.deepEqual(pickedRows([...clicked.set], [], undefined), ['b']);
});

test('a refused rename says why, once; with no row there is nothing to say', async () => {
  const server = await createServer({ root: fileURLToPath(new URL('..', import.meta.url)), server: { middlewareMode: true, ws: false }, appType: 'custom', logLevel: 'error' });
  try {
    globalThis.window ??= {};
    const { askRename } = await server.ssrLoadModule('/src/pages/chats/actions/renaming.ts');
    const { notices } = await server.ssrLoadModule('/src/shell/store.ts');
    askRename('agy', []);
    assert.deepEqual(notices.value, []);
    askRename('agy', [row('1', 'a')]);
    askRename('agy', [row('1', 'a')]);
    assert.deepEqual(notices.value.map((n) => [n.id, n.kind, n.text]), [['rename-block', 'info', 'Rename it in Antigravity']]);
    notices.value[0].dismiss();
    assert.deepEqual(notices.value, []);
  } finally {
    await server.close();
  }
});
