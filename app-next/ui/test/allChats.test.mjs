import { test } from 'node:test';
import assert from 'node:assert/strict';
import { bySource, chosenSources, listOf, mergedData, oneProfile, profileData, sourcesOf, storageBlock } from '../src/pages/chats/all.ts';

const row = (id, profileId, source, project = 'p') => ({ id, title: id, when: '', depth: 0, hasChildren: false, project, activity: 1, profileId, profileName: profileId, source });
const result = {
  chats: [row('x', 'Default', 'Desktop'), row('x', 'work', 'Desktop'), row('y', 'work', 'Desktop', 'q'), row('z', '', 'CLI')],
  projects: [{ key: 'p', name: 'p', count: 3, missing: false }, { key: 'q', name: 'q', count: 1, missing: false }],
  loadedAt: 'now', fromCache: false, unread: [],
};
const data = mergedData(result);
const keys = data.chats.map((c) => c.id);

test('a chat two profiles list is two rows, each with its own tick', () => {
  assert.equal(new Set(keys).size, 4);
  assert.deepEqual(data.chats.map((c) => c.chatId), ['x', 'x', 'y', 'z']);
});

test('the source filter keeps the chosen sources; none chosen keeps all', () => {
  assert.deepEqual(sourcesOf(data.chats), ['CLI', 'Desktop']);
  assert.equal(data.chats.filter(bySource([])).length, 4);
  assert.deepEqual(data.chats.filter(bySource(['CLI'])).map((c) => c.chatId), ['z']);
  assert.equal(data.chats.filter(bySource(['CLI', 'Desktop'])).length, 4);
  // a source that no row has any more is not asked for
  assert.deepEqual(chosenSources(['CLI', 'gone'], data.chats), ['CLI']);
});

test('actions are enabled only for ticks of one profile', () => {
  const ticked = (...i) => new Set(i.map((n) => keys[n]));
  assert.deepEqual(oneProfile(data.chats, ticked(1, 2)), { profileId: 'work' });
  assert.deepEqual(oneProfile(data.chats, ticked()), { why: 'Tick a chat first' });
  assert.deepEqual(oneProfile(data.chats, ticked(0, 1)), { why: 'Tick chats of one profile' });
  assert.deepEqual(oneProfile(data.chats, ticked(3)), { why: 'Tick chats of one profile' });
});

test('the actions of one profile get its own chat ids', () => {
  const own = profileData(data, 'work');
  assert.deepEqual(own.chats.map((c) => c.id), ['x', 'y']);
  assert.deepEqual(own.projects.map((p) => p.key), ['p', 'q']);
});

test('a list is known by the profile id for Claude and the shell key for another harness', () => {
  assert.equal(listOf('claude', 'work'), 'work');
  assert.equal(listOf('codex', 'work'), 'codex|work');
});

test('the Storage actions take ticks of one profile, or of command-line chats alone', () => {
  const ticked = (...i) => new Set(i.map((n) => keys[n]));
  assert.equal(storageBlock(data.chats, ticked()), 'Tick a chat first');
  assert.equal(storageBlock(data.chats, ticked(1, 2)), undefined);
  assert.equal(storageBlock(data.chats, ticked(3)), undefined);
  assert.equal(storageBlock(data.chats, ticked(0, 1)), 'Tick chats of one profile');
  assert.equal(storageBlock(data.chats, ticked(2, 3)), 'Tick chats of one profile');
});
