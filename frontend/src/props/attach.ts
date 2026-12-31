import { Matrix4, Vector3 } from 'three';
import type { BoneDto, ModelDto } from '../api/types';
import type { PoseSolver } from '../mmd/pose';
import type { Placement, Prop, Vec3 } from './props';

const ONE = new Vector3(1, 1, 1);

/**
 * World matrix of a bone as it is drawn: composed from the local transforms
 * up to the root. `solver.world` is only refreshed in deform order, so it can
 * lag behind for bones whose parents are moved later in the frame.
 */
export function shownBoneMatrix(solver: Pick<PoseSolver, 'localT' | 'localR'>, bones: readonly Pick<BoneDto, 'parent'>[], index: number): Matrix4 {
  const out = new Matrix4();
  const local = new Matrix4();
  for (let i = index, guard = 0; i >= 0 && i < bones.length && guard < bones.length; guard++) {
    out.premultiply(local.compose(solver.localT[i], solver.localR[i], ONE));
    if (bones[i].parent === i) break;
    i = bones[i].parent;
  }
  return out;
}

export const hasBone = (model: ModelDto | null, name: string) => !!model?.bones.some((b) => b.name === name);

/** The usual places to attach to, with the bone each one means for this model (null: it has none). */
export function attachShortcuts(model: ModelDto): { label: string; bone: string | null }[] {
  const first = (...names: string[]) => names.find((n) => hasBone(model, n)) ?? null;
  return [
    { label: '右手', bone: first('右ダミー', '右手首') },
    { label: '左手', bone: first('左ダミー', '左手首') },
    { label: '頭', bone: first('頭') },
  ];
}

/** Where a prop goes first: the bone itself, or for a wrist the palm (halfway to the middle finger). */
export function defaultPlacement(model: ModelDto | null, bone: string | null): Placement {
  const at = (name: string) => model?.bones.find((b) => b.name === name)?.position;
  const side = /^(左|右)手首$/.exec(bone ?? '')?.[1];
  const wrist = side && at(`${side}手首`);
  const finger = side && at(`${side}中指１`);
  const position: Vec3 = wrist && finger ? [(finger[0] - wrist[0]) / 2, (finger[1] - wrist[1]) / 2, (finger[2] - wrist[2]) / 2] : [0, 0, 0];
  return { position, rotation: [0, 0, 0] };
}

const key = (bone: string | null) => bone ?? '';

/** All placements of a prop, by bone name ('' = world), the current one included. */
export const allPlacements = (p: Prop): Record<string, Placement> => ({
  ...p.placements,
  [key(p.attach)]: { position: p.position, rotation: p.rotation },
});

/** Attaches a prop to a bone (null: the world), where it was placed on it last time or at the default. */
export function attachProp(p: Prop, bone: string | null, model: ModelDto | null): Prop {
  if (bone === p.attach) return p;
  const placements = allPlacements(p);
  const { position, rotation } = placements[key(bone)] ?? defaultPlacement(model, bone);
  return { ...p, attach: bone, position, rotation, placements, warning: undefined };
}
