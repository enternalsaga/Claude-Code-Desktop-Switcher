import { test } from 'node:test';
import assert from 'node:assert/strict';
import { cliKeepsFolder, folderGone, leftOut, movable, relocateBlock } from '../src/pages/chats/relocate.ts';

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
