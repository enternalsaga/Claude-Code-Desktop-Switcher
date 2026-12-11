// Run by "npm test": how a size on disk reads, in the chat list and on Storage.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { size } from '../src/shell/format.ts';

test('a size reads in the largest unit that fits, with one decimal at most', () => {
  assert.equal(size(0), '0 B');
  assert.equal(size(1023), '1023 B');
  assert.equal(size(1536), '1.5 KB');
  assert.equal(size(72 * 1024 * 1024), '72 MB');
  assert.equal(size(3.25 * 1024 ** 3), '3.3 GB');
});
