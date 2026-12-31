import { expect, test } from 'vitest';
import { isModelFile } from '../files';

test.each([
  ['miku.pmx', true],
  ['Avatar.VRM', true],
  ['hammer.glb', true],
  ['model.zip', true],
  ['walk.vmd', false],
  ['vrm.png', false],
])('isModelFile(%s) is %s', (name, expected) => {
  expect(isModelFile({ file: new File([], name), path: name })).toBe(expected);
});
