import { test } from 'node:test';
import assert from 'node:assert/strict';
import { fileURLToPath } from 'node:url';
import { createServer } from 'vite';
import { cliKeepsFolder, dropTarget, folderGone, headerDrop, leftOut, movable, relocateBlock } from '../src/pages/chats/relocate.ts';

const t = (chatId, profileId = 'work') => ({ profileId, chatId, title: chatId });
const data = {
  chats: [{ id: 'a', project: 'D:\\gone' }, { id: 'b', project: 'D:\\here' }],
  projects: [{ key: 'D:\\gone', missing: true }, { key: 'D:\\here', missing: false }],
};
const gone = (x) => folderGone(data, x.chatId);

test('a chat is gone when the group it is drawn in has its folder not found', () => {
  assert.equal(folderGone(data, 'a'), true);
  assert.equal(folderGone(data, 'b'), false);
  assert.equal(folderGone(data, 'nope'), false);
  assert.equal(folderGone(null, 'a'), false);
});

test('only chats whose folder is gone are relocated, and a command-line chat never', () => {
  assert.deepEqual(movable([t('a'), t('b'), t('a', '')], gone).map((x) => x.chatId), ['a']);
  assert.equal(relocateBlock('claude', [t('a'), t('b')], gone), '');
  assert.equal(leftOut([t('a'), t('b'), t('b')], [t('a')]), '2 other chats are left as they are: the folder exists, or it is a command-line chat.');
});

test('what cannot be relocated says why', () => {
  assert.equal(relocateBlock('claude', [], gone), 'Tick a chat first');
  assert.equal(relocateBlock('claude', [t('b')], gone), 'Its folder exists');
  assert.equal(relocateBlock('codex', [t('b'), t('b')], gone), 'Their folders exist');
  assert.equal(relocateBlock('claude', [t('a', '')], gone), cliKeepsFolder);
  assert.equal(relocateBlock('agy', [t('a')], gone), 'Only Claude and Codex chats can be relocated');
});

const rows = [{ id: 'a', project: 'D:\\gone' }, { id: 'b', project: 'D:\\here' }, { id: 'c', project: 'D:\\other' }];
const projects = [...data.projects, { key: 'D:\\other', missing: false }, { key: '', missing: false }];
const over = (folder, ids = ['a'], list = 'chats', sameList = true, harness = 'claude') => dropTarget({ rows, projects, ids, list, sameList, harness }, folder);

test('a chat dropped on the header of a folder that exists is relocated there, the whole dragged group with it', () => {
  assert.deepEqual(over('D:\\here'), { folder: 'D:\\here', ids: ['a'] });
  // one that is already in the group stays in the drop: relocate leaves it out and says so
  assert.deepEqual(over('D:\\here', ['a', 'b']), { folder: 'D:\\here', ids: ['a', 'b'] });
  assert.deepEqual(over('D:\\here', ['a'], 'chats', true, 'codex'), { folder: 'D:\\here', ids: ['a'] });
});

test('a header takes no drop from its own chats, a missing folder, no project, another list or a harness without relocate', () => {
  assert.equal(over('D:\\here', ['b']), null);
  assert.equal(over('D:\\gone', ['c']), null);
  assert.equal(over('', ['a']), null);
  assert.equal(over('D:\\nowhere'), null);
  assert.equal(over('D:\\here', ['a'], 'from'), null);
  assert.equal(over('D:\\here', ['a'], 'chats', false), null);
  assert.equal(over('D:\\here', ['a'], 'chats', true, 'agy'), null);
  // its folder exists: relocate would not move it
  assert.equal(over('D:\\here', ['c']), null);
});

test('a header means relocate, a refusal, or top level as before for a child on its own header', () => {
  const drag = (ids) => ({ rows, projects, ids, list: 'chats', sameList: true, harness: 'claude' });
  const drawnIn = (id) => rows.find((r) => r.id === id)?.project;
  const at = (ids, folder, child = false) => headerDrop(drag(ids), folder, drawnIn, () => child);
  assert.deepEqual(at(['a'], 'D:\\here'), { folder: 'D:\\here' });
  assert.equal(at(['b'], 'D:\\here', true), undefined);
  assert.deepEqual(at(['b'], 'D:\\here'), { why: 'they are in this group already' });
  assert.deepEqual(at(['a'], 'D:\\gone'), { why: 'they are in this group already' });
  assert.deepEqual(at(['a'], ''), { why: 'a chat can be relocated only to another folder that exists' });
  assert.deepEqual(at(['c'], 'D:\\here'), { why: 'only a chat whose folder was not found can be relocated' });
});

test('the drag says that a dialog follows, and a refused header says so', async () => {
  const server = await createServer({ root: fileURLToPath(new URL('..', import.meta.url)), server: { middlewareMode: true, ws: false }, appType: 'custom', logLevel: 'error' });
  try {
    globalThis.window ??= {};
    const { hintOf, chipOf } = await server.ssrLoadModule('/src/components/treeDrag/drop.ts');
    const source = { list: 'chats', profile: 'p', rows, ids: ['a'] };
    const drop = { mode: 'folder', folder: 'D:\\here', name: 'here' };
    assert.equal(hintOf(drop, source, (id) => id, (id) => id), 'Drop: Relocate here\u2026 (this chat into \u2018here\u2019, asks first) \u00b7 Esc: cancel');
    assert.equal(chipOf(drop, ['a'], (id) => id), 'a \u00b7 Relocate here\u2026');
    assert.equal(hintOf({ mode: 'no', why: 'it is gone' }, source, (id) => id, (id) => id), 'Not here: it is gone. \u00b7 Esc: cancel');
  } finally {
    await server.close();
  }
});
