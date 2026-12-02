import assert from 'node:assert/strict';
import test from 'node:test';
import { templateNames } from './template-pairs.mjs';

const kinds = ['mjml', 'html.liquid', 'txt.liquid'];
const groups = () => new Map(kinds.map(kind => [kind, ['welcome']]));

test('complete pairs preserve the existing names in deterministic order', () => {
  const input = new Map(kinds.map(kind => [kind, ['welcome', 'password-reset', 'email-confirmation']]));
  assert.deepEqual(templateNames(input), ['email-confirmation', 'password-reset', 'welcome']);
});

for (const missing of kinds) {
  test(`rejects a template missing .${missing} without changing the input`, () => {
    const input = groups();
    input.set(missing, []);
    const before = structuredClone(input);
    assert.throws(() => templateNames(input), {
      message: `Orphan email template: welcome is missing .${missing}`,
    });
    assert.deepEqual(input, before);
  });
}

for (const orphan of kinds) {
  test(`rejects an orphan .${orphan} with no counterparts`, () => {
    const input = new Map(kinds.map(kind => [kind, kind === orphan ? ['orphan'] : []]));
    const missing = kinds.find(kind => kind !== orphan);
    assert.throws(() => templateNames(input), {
      message: `Orphan email template: orphan is missing .${missing}`,
    });
  });
}

test('rejects an empty template collection', () => {
  assert.throws(() => templateNames(new Map(kinds.map(kind => [kind, []]))), {
    message: 'No email templates found.',
  });
});

test('rejects non-portable template names', () => {
  assert.throws(() => templateNames(new Map(kinds.map(kind => [kind, ['Welcome']]))), {
    message: 'Invalid template name: Welcome',
  });
});
