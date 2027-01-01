import { Matrix4, Vector3 } from 'three';
import { expect, test } from 'vitest';
import type { ModelDto } from '../../api/types';
import { createProp, duplicateProp, isPropFile, propMatrix, toThreeMatrix, type Prop } from '../props';

const model = (name: string, pmxPath = 'dir/tool.pmx') => ({ name, pmxPath }) as ModelDto;

const near = (v: Vector3, expected: number[]) => v.toArray().forEach((c, i) => expect(c).toBeCloseTo(expected[i], 5));

test('new props get distinct names, copies share the model', () => {
  const a = createProp(model('玉'), []);
  const b = duplicateProp(a, [a]);
  const c = duplicateProp(b, [a, b]);
  expect([a, b, c].map((p) => p.name)).toEqual(['玉', '玉 (2)', '玉 (3)']);
  expect(new Set([a.id, b.id, c.id]).size).toBe(3);
  expect(c.model).toBe(a.model);
  expect(createProp(model(''), []).name).toBe('tool');
});

test('scales, turns around Y, X, Z and moves', () => {
  const p: Prop = { ...createProp(model('a'), []), position: [1, 2, 3], rotation: [90, 90, 0], scale: 2 };
  // (0,0,1) -> scaled (0,0,2) -> X by 90: (0,-2,0) -> Y leaves it
  near(new Vector3(0, 0, 1).applyMatrix4(propMatrix(p)), [1, 0, 3]);
  // (0,1,0) -> (0,2,0) -> X: (0,0,2) -> Y by 90: (2,0,0)
  near(new Vector3(0, 1, 0).applyMatrix4(propMatrix(p)), [3, 2, 3]);
});

test('an attached prop keeps its hold point on the bone', () => {
  // Bone at (5,0,0), turned by 90 degrees around Z: its X axis points up.
  const bone = new Matrix4().makeRotationZ(Math.PI / 2).setPosition(5, 0, 0);
  const at = (rotation: Prop['rotation'], scale: number): Prop => ({ ...createProp(model('a'), []), attach: '右手首', position: [1, 0, 0], rotation, scale, hold: [0, 3, 0] });
  for (const p of [at([0, 0, 0], 1), at([30, -50, 70], 1), at([30, -50, 70], 2.5)]) near(new Vector3(0, 3, 0).applyMatrix4(propMatrix(p, bone)), [5, 1, 0]);
  // 1 above the hold point, scaled by 2: along the bone's Y axis (world -X), with X by 90 along its Z axis.
  near(new Vector3(0, 4, 0).applyMatrix4(propMatrix(at([0, 0, 0], 2), bone)), [3, 1, 0]);
  near(new Vector3(0, 4, 0).applyMatrix4(propMatrix(at([90, 0, 0], 2), bone)), [5, 1, 2]);
});

test('three.js space mirrors Z on both sides', () => {
  const m = propMatrix({ ...createProp(model('a'), []), position: [1, 2, 3], rotation: [10, 20, 30], scale: 1.5 });
  const mirror = new Matrix4().makeScale(1, 1, -1);
  const expected = mirror.clone().multiply(m).multiply(mirror);
  toThreeMatrix(m).elements.forEach((e, i) => expect(e).toBeCloseTo(expected.elements[i], 10));
});

test('GLB files are props', () => {
  expect(isPropFile('a/Hammer.GLB')).toBe(true);
  expect(isPropFile('a/glb.pmx')).toBe(false);
});
