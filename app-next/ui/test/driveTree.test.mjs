import { test } from 'node:test';
import assert from 'node:assert/strict';
import { driveGroups } from '../src/pages/drive/tree.ts';

const row = (chatKey, project, parent = null) => ({ chatKey, project, parent, activity: 0 });
const shape = (groups) => groups.map((g) => `${g.project.name} ${g.total}: ${g.rows.map((r) => '-'.repeat(r.depth) + r.chatKey).join(' ')}`);

// newest first, as the host sends them: a child and a grandchild come before their parent
const rows = [row('c', 'H:\\code\\beta', 'b'), row('o', 'D:\\alpha'), row('b', 'H:\\code\\elsewhere', 'a'), row('a', 'H:\\code\\beta'), row('n', ''), row('x', '', 'gone')];

test('chats are grouped by the project of their top chat and nest under their parent', () => {
  assert.deepEqual(shape(driveGroups(rows)), ['alpha 1: o', 'beta 3: a -b --c', 'No folder 2: n x']);
});

test('a chat whose parent is filtered out goes under the nearest shown one, in the same group', () => {
  const groups = driveGroups(rows, (r) => r.chatKey !== 'b' && r.chatKey !== 'o');
  assert.deepEqual(shape(groups), ['beta 3: a -c', 'No folder 2: n x']);
  assert.deepEqual(shape(driveGroups(rows, (r) => r.chatKey === 'c')), ['beta 3: c']);
  assert.equal(groups[0].rows[0].hasChildren, true);
});

test('chats that are each other’s parent are drawn rather than lost', () => {
  assert.deepEqual(shape(driveGroups([row('p', '', 'q'), row('q', '', 'p')])), ['No folder 2: p -q']);
});
