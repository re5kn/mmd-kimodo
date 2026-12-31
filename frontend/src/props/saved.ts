import type { ModelDto } from '../api/types';
import { allPlacements, attachProp, hasBone } from './attach';
import type { Placement, Prop, Vec3 } from './props';

/**
 * How a prop is attached is saved in the browser per pair of main model and
 * prop, by name. Copies of a prop are told apart by their number.
 */
const STORAGE_PREFIX = 'mmd-kimodo.prop.';

type Saved = Pick<Prop, 'attach' | 'scale' | 'hold'> & { placements: Record<string, Placement> };

const modelKey = (m: ModelDto) => m.name || m.pmxPath;

const storageKey = (main: ModelDto, p: Prop) => STORAGE_PREFIX + JSON.stringify([modelKey(main), modelKey(p.model), p.copy]);

/** The lowest number that no other prop with the same model has. */
export function copyNumber(model: ModelDto, others: readonly Prop[]): number {
  const taken = others.filter((p) => modelKey(p.model) === modelKey(model)).map((p) => p.copy);
  let n = 0;
  while (taken.includes(n)) n++;
  return n;
}

export function savePropSetup(main: ModelDto, p: Prop): void {
  try {
    const saved: Saved = { attach: p.attach, scale: p.scale, hold: p.hold, placements: allPlacements(p) };
    globalThis.localStorage?.setItem(storageKey(main, p), JSON.stringify(saved));
  } catch {
    // Storage may be unavailable (private mode); the setup then lasts for this session.
  }
}

const isVec3 = (v: unknown): v is Vec3 => Array.isArray(v) && v.length === 3 && v.every((c) => typeof c === 'number' && Number.isFinite(c));

function readSaved(main: ModelDto, p: Prop): Saved | null {
  try {
    const s = JSON.parse(globalThis.localStorage?.getItem(storageKey(main, p)) ?? 'null') as Partial<Saved> | null;
    if (!s || !(typeof s.scale === 'number' && s.scale > 0) || !isVec3(s.hold) || !(s.attach === null || typeof s.attach === 'string')) return null;
    const placements = Object.fromEntries(Object.entries(s.placements ?? {}).filter(([, v]) => isVec3(v?.position) && isVec3(v?.rotation)));
    if (!placements[s.attach ?? '']) return null;
    return { attach: s.attach, scale: s.scale, hold: s.hold, placements };
  } catch {
    return null;
  }
}

/**
 * Fits a prop to the main model it is now shown with: the setup saved for the
 * pair, else the current one. A prop whose bone the model lacks goes to the world.
 */
export function fitPropTo(main: ModelDto | null, p: Prop): Prop {
  if (!main) return p;
  const saved = readSaved(main, p);
  const next: Prop = saved ? { ...p, ...saved, ...saved.placements[saved.attach ?? ''], warning: undefined } : p;
  if (next.attach === null || hasBone(main, next.attach)) return next;
  return { ...attachProp(next, null, main), warning: `このモデルに「${next.attach}」がないため、ワールドに置きました` };
}
