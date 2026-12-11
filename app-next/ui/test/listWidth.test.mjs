import assert from 'node:assert/strict';
import { test } from 'node:test';
import { minWidth } from '../src/components/listWidth.ts';

test('a list is as narrow as its fixed columns and the minimum of its stretching ones', () => {
  assert.equal(minWidth('30px minmax(200px,1fr) 84px 72px'), 386);
  assert.equal(minWidth('minmax(200px,1fr) 78px 76px'), 354);
});

test('a stretching column with no minimum asks for no room', () => {
  assert.equal(minWidth('30px minmax(0,1.4fr) 80px minmax(0,176px) 1fr'), 110);
});
