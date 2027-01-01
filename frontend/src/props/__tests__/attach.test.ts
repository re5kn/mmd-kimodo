import { Matrix4, Quaternion, Vector3 } from 'three';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import type { ModelDto } from '../../api/types';
import { attachProp, attachShortcuts, shownBoneMatrix } from '../attach';
import { createProp, duplicateProp } from '../props';
import { fitPropTo, savePropSetup } from '../saved';

const main = (name: string, bones: Record<string, [number, number, number]>) =>
  ({ name, pmxPath: `${name}.pmx`, bones: Object.entries(bones).map(([n, position]) => ({ name: n, position, parent: -1 })) }) as unknown as ModelDto;

const miku = main('ミク', { 右手首: [-6, 14, 0], 右中指１: [-7, 13, 0.5], 左手首: [6, 14, 0], 頭: [0, 16, 0] });
const hammer = main('金槌', { センター: [0, 0, 0] });

beforeEach(() => {
  const data = new Map<string, string>();
  vi.stubGlobal('localStorage', { getItem: (k: string) => data.get(k) ?? null, setItem: (k: string, v: string) => void data.set(k, v) });
});
afterEach(() => vi.unstubAllGlobals());

test('the drawn matrix of a bone includes all its parents', () => {
  const turn = new Quaternion().setFromAxisAngle(new Vector3(0, 0, 1), Math.PI / 2);
  const solver = { localT: [new Vector3(1, 0, 0), new Vector3(2, 0, 0)], localR: [turn, new Quaternion()] };
  const m = shownBoneMatrix(solver, [{ parent: -1 }, { parent: 0 }], 1);
  const expected = new Matrix4().makeRotationZ(Math.PI / 2).setPosition(1, 2, 0);
  m.elements.forEach((e, i) => expect(e).toBeCloseTo(expected.elements[i], 10));
});

test('hands use the dummy bone when there is one', () => {
  expect(attachShortcuts(miku).map((s) => s.bone)).toEqual(['右手首', '左手首', '頭']);
  expect(attachShortcuts(main('x', { 右ダミー: [0, 0, 0], 右手首: [0, 0, 0] })).map((s) => s.bone)).toEqual(['右ダミー', null, null]);
});

test('starts in the palm and remembers the placement per bone', () => {
  let p = attachProp(createProp(hammer, []), '右手首', miku);
  expect(p.position).toEqual([-0.5, -0.5, 0.25]);
  p = { ...p, rotation: [90, 0, 0] };
  p = attachProp(p, '左手首', miku); // no 左中指１
  expect([p.position, p.rotation]).toEqual([[0, 0, 0], [0, 0, 0]]);
  p = attachProp(p, '右手首', miku);
  expect([p.position, p.rotation]).toEqual([[-0.5, -0.5, 0.25], [90, 0, 0]]);
});

test('restores the setup of the pair, copies separately', () => {
  const a = { ...attachProp(createProp(hammer, []), '右手首', miku), scale: 2, hold: [0, 1, 0] as const };
  const b = attachProp(duplicateProp(a, [a]), '頭', miku);
  savePropSetup(miku, a);
  savePropSetup(miku, b);

  const a2 = fitPropTo(miku, createProp(hammer, []));
  const b2 = fitPropTo(miku, createProp(hammer, [a2]));
  expect(a2).toMatchObject({ attach: '右手首', position: [-0.5, -0.5, 0.25], scale: 2, hold: [0, 1, 0] });
  expect(b2.attach).toBe('頭');
  expect(fitPropTo(main('別', { 頭: [0, 0, 0] }), createProp(hammer, [])).attach).toBeNull();
});

test('a prop goes to the world with a warning when the bone is gone', () => {
  const p = attachProp(createProp(hammer, []), '右手首', miku);
  savePropSetup(miku, p);
  const moved = fitPropTo(main('箱', { センター: [0, 0, 0] }), p);
  expect(moved.attach).toBeNull();
  expect(moved.position).toEqual([0, 0, 0]);
  expect(moved.warning).toContain('右手首');
  // Back on the first model it is in the hand again.
  expect(fitPropTo(miku, moved)).toMatchObject({ attach: '右手首', warning: undefined });
});

test('ignores broken saved data', () => {
  const p = createProp(hammer, []);
  savePropSetup(miku, p);
  vi.stubGlobal('localStorage', { getItem: () => '{"attach":"頭","scale":"x"}' });
  expect(fitPropTo(miku, p)).toBe(p);
});
