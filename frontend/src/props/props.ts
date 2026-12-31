import { Euler, MathUtils, Matrix4, Quaternion, Vector3 } from 'three';
import type { ModelDto } from '../api/types';

export type Vec3 = readonly [number, number, number];

/** Where something is placed, in PMX coordinates (left-handed, front is -Z). */
export interface Placement {
  position: Vec3;
  /** Degrees, turned around Y, then X, then Z (as PMX rigid bodies). */
  rotation: Vec3;
}

/** A model shown next to the main one, moved as one solid piece in its rest pose. */
export interface Prop extends Placement {
  id: string;
  name: string;
  /** Copies of a prop share this object (and so its geometry and textures). */
  model: ModelDto;
  visible: boolean;
  scale: number;
}

let nextId = 1;
const newPropId = () => `prop-${nextId++}`;

/** GLB files are always props; PMX files are when added as such. */
export const isPropFile = (path: string) => /\.glb$/i.test(path);

/** `name`, or `name (2)`, `name (3)` ... when it is taken. */
export function uniqueName(name: string, taken: readonly string[]): string {
  const base = name.replace(/ \(\d+\)$/, '');
  let out = name;
  for (let i = 2; taken.includes(out); i++) out = `${base} (${i})`;
  return out;
}

export function createProp(model: ModelDto, others: readonly Prop[]): Prop {
  const file = model.pmxPath.split('/').pop()!.replace(/\.[^.]+$/, '');
  return {
    id: newPropId(),
    name: uniqueName(model.name || file, others.map((p) => p.name)),
    model,
    visible: true,
    position: [0, 0, 0],
    rotation: [0, 0, 0],
    scale: 1,
  };
}

export function duplicateProp(prop: Prop, others: readonly Prop[]): Prop {
  return { ...prop, id: newPropId(), name: uniqueName(prop.name, others.map((p) => p.name)) };
}

const ONE = new Vector3(1, 1, 1);

export function placementMatrix(p: Placement, out = new Matrix4()): Matrix4 {
  const [x, y, z] = p.rotation.map((d) => MathUtils.degToRad(d));
  return out.compose(new Vector3(...p.position), new Quaternion().setFromEuler(new Euler(x, y, z, 'YXZ')), ONE);
}

/** World matrix of a prop in PMX coordinates. */
export function propMatrix(p: Prop, out = new Matrix4()): Matrix4 {
  return placementMatrix(p, out).scale(new Vector3(p.scale, p.scale, p.scale));
}

/** The same transform in three.js space (Z mirrored): M' = S M S. */
export function toThreeMatrix(m: Matrix4, out = new Matrix4()): Matrix4 {
  out.copy(m);
  for (const i of [2, 6, 8, 9, 11, 14]) out.elements[i] = -out.elements[i];
  return out;
}
