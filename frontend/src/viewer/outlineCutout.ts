import * as THREE from 'three';

const MARK = 'outlineCutout';

/**
 * Lets the outlines of cut-out materials (alphaCutoff > 0) skip the parts
 * their texture cuts away; OutlineEffect itself knows no textures, so hidden
 * skin under clothes would keep its outline.
 *
 * Call while OutlineEffect has its own materials on the mesh (the scene's
 * onBeforeRender). `sources` are the materials being outlined, same order.
 */
export function cutOutlines(materials: readonly THREE.Material[], sources: readonly { map: THREE.Texture | null; alphaCutoff?: number | null }[]): void {
  materials.forEach((mat, i) => {
    const src = sources[i];
    if (!(mat instanceof THREE.ShaderMaterial) || mat.type !== 'OutlineEffect') return;
    if (!src?.map || !src.alphaCutoff || mat.userData[MARK]) return;
    mat.userData[MARK] = true;
    // `map` makes three.js pass the texture coordinates (vMapUv) on.
    (mat as THREE.ShaderMaterial & { map?: THREE.Texture }).map = src.map;
    mat.uniforms.map = { value: src.map };
    mat.uniforms.mapTransform = { value: new THREE.Matrix3() };
    mat.uniforms.cutoff = { value: src.alphaCutoff };
    mat.fragmentShader =
      'uniform sampler2D map;\nuniform float cutoff;\nvarying vec2 vMapUv;\n' +
      mat.fragmentShader.replace('void main() {', 'void main() {\n  if ( texture2D( map, vMapUv ).a < cutoff ) discard;');
  });
}
