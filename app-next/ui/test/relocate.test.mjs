import { test } from 'node:test';
import assert from 'node:assert/strict';
import { fileURLToPath } from 'node:url';
import { createServer } from 'vite';
import { byHand, cliKeepsFolder, confirmLines, dropTarget, folderGone, headerDrop, leftOut, movable, relocateBlock, undoMoves } from '../src/pages/chats/relocate.ts';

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

test('any chat of a profile is relocated, its folder gone or not, and a command-line chat never', () => {
  assert.deepEqual(movable([t('a'), t('b'), t('a', '')]).map((x) => x.chatId), ['a', 'b']);
  assert.equal(relocateBlock('claude', [t('b')]), '');
  assert.equal(relocateBlock('codex', [t('b'), t('a', '')]), '');
  assert.equal(leftOut([t('a'), t('b', ''), t('c', '')], [t('a')]), '2 other chats are left as they are: a command-line chat keeps the folder it was started in.');
  assert.equal(leftOut([t('a'), t('b', '')], [t('a')]), '1 other chat is left as it is: a command-line chat keeps the folder it was started in.');
  assert.equal(leftOut([t('a')], [t('a')]), '');
});

test('what cannot be relocated says why', () => {
  assert.equal(relocateBlock('claude', []), 'Tick a chat first');
  assert.equal(relocateBlock('claude', [t('a', '')]), cliKeepsFolder);
  assert.equal(relocateBlock('agy', [t('a')]), 'Only Claude and Codex chats can be relocated');
});

test('the confirmation says what moves, what stays, and for Claude what the CLI picker will not list', () => {
  assert.deepEqual(confirmLines('claude', 'D:\\here', ['Work', 'Home'], true), [
    'Their folder becomes D:\\here',
    'Changes the chat record in Work, Home; each profile has to be closed. The transcript stays where it is.',
    'A bare "claude --resume" picker in the new folder will not list the chat; Desktop and "claude --resume <id>" keep working.',
    'Paths already inside the conversation stay as they were.',
    'It will work in D:\\here from now on.',
  ]);
  assert.deepEqual(confirmLines('codex', 'D:\\here', [], false), [
    'Their folder becomes D:\\here',
    'Asks Codex to use that folder; the Codex profile has to be closed. The chat file stays as it is.',
    'Paths already inside the conversation stay as they were.',
  ]);
});

test('Undo goes back to each chat\'s own old folder, and a row without one is named for doing it by hand', () => {
  const row = (chatId, status, oldFolder = null) => ({ profileId: 'work', chatId, status, oldFolder });
  const done = [row('a', 'done', 'D:\\one'), row('b', 'done', 'D:\\two'), row('c', 'done', 'D:\\one'), row('d', 'skipped', 'D:\\one'), row('e', 'done')];
  assert.deepEqual(undoMoves(done), [
    { folder: 'D:\\one', items: [{ profileId: 'work', chatId: 'a' }, { profileId: 'work', chatId: 'c' }] },
    { folder: 'D:\\two', items: [{ profileId: 'work', chatId: 'b' }] },
  ]);
  assert.deepEqual(byHand(done).map((r) => r.chatId), ['e']);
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
});

test('a chat whose folder exists is dropped on another folder too', () => {
  assert.deepEqual(over('D:\\here', ['c']), { folder: 'D:\\here', ids: ['c'] });
  // already there on disk: nothing to move
  assert.equal(over('D:\\other', ['c']), null);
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
  assert.deepEqual(at(['c'], 'D:\\here'), { folder: 'D:\\here' });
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
