import { after, before, test } from 'node:test';
import assert from 'node:assert/strict';
import { fileURLToPath } from 'node:url';
import { createServer } from 'vite';

let server;
let tree;
before(async () => {
  server = await createServer({ root: fileURLToPath(new URL('..', import.meta.url)), server: { middlewareMode: true, ws: false }, appType: 'custom', logLevel: 'error' });
  tree = await server.ssrLoadModule('/src/components/Tree.tsx');
});
after(() => server.close());

// the element of class `tw` in what TreeTitle returns
const chevronOf = (vnode) => [vnode.props.children].flat().find((child) => child?.props?.class === 'tw');
const node = { depth: 0, hasChildren: true };

test('the chevron of a chat with children is a button that toggles it', () => {
  let clicks = 0;
  for (const open of [true, false]) {
    const chevron = chevronOf(tree.TreeTitle({ node, open, onToggle: () => clicks++, children: 'a' }));
    assert.equal(chevron.type, 'button');
    assert.equal(chevron.props['aria-expanded'], open);
    assert.equal(chevron.props.children.props.name, open ? 'chevD' : 'chevR');
    chevron.props.onClick();
  }
  assert.equal(clicks, 2);
});

test('a list that does not fold keeps a plain mark', () => {
  assert.equal(chevronOf(tree.TreeTitle({ node, children: 'a' })).type, 'span');
});

// what a drop stages, in either pane: dragChat hands every chosen parent to stageParent or stageMove
test('a chat dropped onto a closed parent opens it in that pane', async () => {
  globalThis.window ??= {};
  const { stageMove, stageParent } = await server.ssrLoadModule('/src/pages/chats/actions/staging.ts');
  const { stateOf, update } = await server.ssrLoadModule('/src/pages/chats/store.ts');
  const chat = [{ id: 'dropped', title: 'dropped' }];
  const under = { id: 'parent', title: 'parent' };
  const rows = [{ id: 'parent', depth: 0 }, { id: 'dropped', depth: 1 }];
  const shown = (profile) => tree.unfold(rows, stateOf(profile).collapsed).length;
  const close = (profile) => update(profile, { collapsed: new Set(['parent', 'other']) });

  close('from');
  stageParent('from', chat, under);
  assert.deepEqual([shown('from'), [...stateOf('from').collapsed]], [2, ['other']]);

  // back under its own parent on disk there is nothing left to stage, and the parent opens all the same
  close('from');
  stageParent('from', [], under);
  assert.equal(shown('from'), 2);

  // into the To pane: the pane of the profile it goes to
  close('from');
  close('to');
  stageMove('from', 'to', chat, under);
  assert.deepEqual([shown('to'), shown('from')], [2, 1]);
});

test('what is under a closed chat is left out, down to the next row that is not under it', () => {
  const rows = [['a', 0], ['b', 1], ['c', 2], ['d', 1], ['e', 0], ['f', 1]].map(([id, depth]) => ({ id, depth }));
  const shown = (...closed) => tree.unfold(rows, new Set(closed)).map((r) => r.id).join('');
  assert.equal(shown(), 'abcdef');
  assert.equal(shown('b'), 'abdef');
  assert.equal(shown('a'), 'aef');
  assert.equal(shown('a', 'b', 'e'), 'ae');
  assert.equal(shown('gone'), 'abcdef');
});
