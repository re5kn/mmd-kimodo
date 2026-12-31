import * as THREE from 'three';
import { describe, expect, test } from 'vitest';
import { cutOutlines } from '../outlineCutout';

const outline = () =>
  new THREE.ShaderMaterial({ fragmentShader: 'void main() {\n  gl_FragColor = vec4( 1.0 );\n}' });
const asOutline = () => Object.assign(outline(), { type: 'OutlineEffect' });

describe('cutOutlines', () => {
  const map = new THREE.Texture();

  test('patches only outlines of cut-out materials with a texture', () => {
    const mats = [asOutline(), asOutline(), asOutline(), asOutline()];
    cutOutlines(mats, [{ map, alphaCutoff: 0.5 }, { map, alphaCutoff: 0 }, { map }, { map: null, alphaCutoff: 0.5 }]);
    expect(mats.map((m) => m.fragmentShader.includes('discard'))).toEqual([true, false, false, false]);
    expect(mats[0].uniforms.map.value).toBe(map);
    expect(mats[0].uniforms.cutoff.value).toBe(0.5);
  });

  test('patches once, and leaves the materials of the normal pass alone', () => {
    const mat = asOutline();
    const normal = outline();
    for (let i = 0; i < 2; i++) cutOutlines([mat, normal], [{ map, alphaCutoff: 0.5 }, { map, alphaCutoff: 0.5 }]);
    expect(mat.fragmentShader.match(/discard/g)).toHaveLength(1);
    expect(normal.fragmentShader).not.toContain('discard');
  });
});
