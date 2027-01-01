import assert from 'node:assert/strict';
import { test } from 'node:test';

import { parseAppearance, parseDesign } from './preferences.ts';

test('saved preferences are read back, and anything else falls back to the default', () => {
  assert.equal(parseDesign('verdict'), 'verdict');
  assert.equal(parseAppearance('dark'), 'dark');
  for (const saved of [null, undefined, '', 'map', 'Verdict', '{}']) {
    assert.equal(parseDesign(saved), 'pulse');
    assert.equal(parseAppearance(saved), 'system');
  }
});
