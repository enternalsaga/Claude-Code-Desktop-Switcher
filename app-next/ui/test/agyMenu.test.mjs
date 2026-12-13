// Run by "npm test": the menu of an Antigravity row follows what the host says the row can do.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { agyMenu, canLaunch } from '../src/pages/chats/harness/agyMenu.ts';

const ids = (can, running = false) => agyMenu({ can, running }).map((e) => e.id);

test('the IDE has nothing but launch', () => {
  assert.deepEqual(ids({ rename: false, shortcuts: false, remove: false }), []);
  assert.deepEqual(ids(null), []);
});

test('the app of the computer cannot be deleted', () => {
  assert.deepEqual(ids({ rename: true, shortcuts: true, remove: false }), ['add', 'rename', 'shortcuts', 'quota']);
});

test('an added account can be deleted once it is closed', () => {
  const can = { rename: true, shortcuts: true, remove: true };
  assert.deepEqual(ids(can), ['add', 'rename', 'shortcuts', 'quota', 'delete']);
  assert.equal(agyMenu({ can, running: false }).at(-1).disabled, undefined);
  assert.equal(agyMenu({ can, running: true }).at(-1).disabled, 'Close it first');
});

test('Launch is left out only where the host says so', () => {
  assert.equal(canLaunch({ can: { rename: false, shortcuts: false, remove: false, launch: false } }), false);
  assert.equal(canLaunch({ can: { rename: false, shortcuts: false, remove: false, launch: true } }), true);
  assert.equal(canLaunch({}), true);
});
