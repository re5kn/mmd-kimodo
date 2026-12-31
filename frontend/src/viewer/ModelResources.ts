import * as THREE from 'three';
import { TGALoader } from 'three/addons/loaders/TGALoader.js';
import { DDSLoader } from 'three/addons/loaders/DDSLoader.js';
import { MaterialFlags, type ModelDto } from '../api/types';
import { decodeFloat32, decodeUint16, decodeUint32 } from '../mmd/decode';
import { uvDensity } from './detailMaps';
import { createPresetMaterial, type DisplayPreset, type PresetMaterialSource, type PresetShared } from './displayPresets';
import { SUB_UV_ATTRIBUTE, SphereMode } from './mmdShading';
import { missingTexturePaths, sharedToonIndexFromPath } from './sharedToons';
import { classifySurfaces, propSurface } from './surfaceKind';

/** What a model needs from the viewer that shows it. */
export interface ModelResourceContext {
  /** Stand-in for MMD's toon01..toon10 (index 0 = toon01). */
  sharedToon(index: number): THREE.Texture | null;
  presetShared(preset: DisplayPreset): PresetShared;
  onTextureLoaded(): void;
}

/** Geometry (in three.js space), textures and materials of one loaded model. */
export class ModelResources {
  readonly geometry = new THREE.BufferGeometry();
  /** The geometry's position array (rewritten by vertex morphs). */
  readonly positions: Float32Array;
  readonly materialSources: PresetMaterialSource[];
  readonly missingTextures: string[];
  private readonly textures: THREE.Texture[];
  /** Materials built so far for each display preset (built on first use). */
  private readonly presetMaterials = new Map<DisplayPreset, THREE.Material[]>();

  /** `kind`: props are things, so names like 頭 (of a hammer) do not mean body parts. */
  constructor(model: ModelDto, private readonly context: ModelResourceContext, kind: 'character' | 'prop' = 'character') {
    const geometry = this.geometry;
    const positions = decodeFloat32(model.geometry.positions);
    const normals = decodeFloat32(model.geometry.normals);
    for (let i = 2; i < positions.length; i += 3) {
      positions[i] = -positions[i];
      normals[i] = -normals[i];
    }
    const indices = decodeUint32(model.geometry.indices);
    for (let i = 0; i + 2 < indices.length; i += 3) {
      const t = indices[i + 1];
      indices[i + 1] = indices[i + 2];
      indices[i + 2] = t;
    }
    this.positions = positions;
    const posAttr = new THREE.BufferAttribute(positions, 3);
    posAttr.setUsage(THREE.DynamicDrawUsage);
    geometry.setAttribute('position', posAttr);
    geometry.setAttribute('normal', new THREE.BufferAttribute(normals, 3));
    geometry.setAttribute('uv', new THREE.BufferAttribute(decodeFloat32(model.geometry.uvs), 2));
    const hasSubUv = !!model.geometry.uv1;
    if (model.geometry.uv1) geometry.setAttribute(SUB_UV_ATTRIBUTE, new THREE.BufferAttribute(decodeFloat32(model.geometry.uv1), 2));
    geometry.setAttribute('skinIndex', new THREE.Uint16BufferAttribute(decodeUint16(model.geometry.skinIndices), 4));
    geometry.setAttribute('skinWeight', new THREE.BufferAttribute(decodeFloat32(model.geometry.skinWeights), 4));
    geometry.setIndex(new THREE.BufferAttribute(indices, 1));

    this.missingTextures = missingTexturePaths(model.textures);
    const textures = model.textures.map((t) => (t.url ? this.loadTexture(t.url, t.path) : null));
    this.textures = textures.filter((t): t is THREE.Texture => !!t);

    // Toon images of the model itself are read with clamping (a separate
    // texture object, since the same file may also be used as a color map).
    const toonTextures = new Map<number, THREE.Texture>();
    const toonFor = (shared: boolean, index: number): THREE.Texture | null => {
      if (shared) return context.sharedToon(index);
      const entry = index >= 0 ? model.textures[index] : undefined;
      if (!entry) return null;
      if (!entry.url) {
        // A missing "toon03.bmp" means MMD's own file: use its stand-in.
        const sharedIndex = sharedToonIndexFromPath(entry.path);
        return sharedIndex === null ? null : context.sharedToon(sharedIndex);
      }
      let tex = toonTextures.get(index);
      if (!tex) {
        tex = this.loadTexture(entry.url, entry.path, THREE.ClampToEdgeWrapping);
        toonTextures.set(index, tex);
        this.textures.push(tex);
      }
      return tex;
    };

    const sphereFor = (index: number, mode: number) => {
      const map = index >= 0 ? textures[index] : null;
      if (!map || mode === SphereMode.None || mode > SphereMode.Matcap) return null;
      // Sub-texture spheres need additional UV1; without it MMD shows nothing either.
      if (mode === SphereMode.SubTexture && !hasSubUv) return null;
      return { map, mode };
    };

    const uvs = geometry.getAttribute('uv').array;
    const texturePath = (index: number) => (index >= 0 ? model.textures[index]?.path : undefined);
    const kinds = classifySurfaces(
      model.materials.map((m) => ({ name: m.name, texturePaths: [texturePath(m.textureIndex), texturePath(m.sphereTextureIndex)] })),
    );
    this.materialSources = model.materials.map((m, i) => {
      geometry.addGroup(m.indexStart, m.indexCount, i);
      return {
        kind: kind === 'prop' ? propSurface(kinds[i]) : kinds[i],
        // 0 leaves out the weave of cloth, which would cover wood and plastic too.
        uvDensity: kind === 'prop' ? 0 : uvDensity(positions, uvs, indices, m.indexStart, m.indexCount),
        name: m.name,
        diffuse: [m.diffuse[0], m.diffuse[1], m.diffuse[2], m.diffuse[3]],
        ambient: [m.ambient[0], m.ambient[1], m.ambient[2]],
        specularity: m.specularity,
        specular: [m.specular[0], m.specular[1], m.specular[2]],
        doubleSided: (m.flags & MaterialFlags.DoubleSided) !== 0,
        map: m.textureIndex >= 0 ? textures[m.textureIndex] ?? null : null,
        toon: toonFor(m.sharedToon, m.toonIndex),
        sphere: sphereFor(m.sphereTextureIndex, m.sphereMode),
        alphaCutoff: m.alphaCutoff,
        outline: {
          thickness: m.edgeSize / 300,
          color: [m.edgeColor[0], m.edgeColor[1], m.edgeColor[2]],
          alpha: m.edgeColor[3],
          visible: (m.flags & MaterialFlags.Edge) !== 0 && m.edgeSize > 0 && m.diffuse[3] > 0,
          enabled: (m.flags & MaterialFlags.Edge) !== 0,
        },
      };
    });
  }

  /** The materials for a display preset, built once and reused. `onBuilt` runs on new ones. */
  materialsFor(preset: DisplayPreset, onBuilt?: (materials: THREE.Material[]) => void): THREE.Material[] {
    let mats = this.presetMaterials.get(preset);
    if (!mats) {
      const shared = this.context.presetShared(preset);
      mats = this.materialSources.map((src) => createPresetMaterial(preset, src, shared));
      this.presetMaterials.set(preset, mats);
      onBuilt?.(mats);
    }
    return mats;
  }

  /** Every preset's materials built so far. */
  builtMaterials(): Iterable<THREE.Material[]> {
    return this.presetMaterials.values();
  }

  dispose(): void {
    this.geometry.dispose();
    for (const mats of this.presetMaterials.values()) for (const m of mats) m.dispose();
    this.presetMaterials.clear();
    for (const t of this.textures) t.dispose();
  }

  private loadTexture(url: string, path: string, wrap: THREE.Wrapping = THREE.RepeatWrapping): THREE.Texture {
    const ext = path.toLowerCase().split('.').pop() ?? '';
    const setup = (t: THREE.Texture) => {
      t.flipY = false; // PMX UVs use a top-left origin
      t.colorSpace = THREE.SRGBColorSpace;
      t.wrapS = t.wrapT = wrap;
    };
    const onLoad = (t: THREE.Texture) => {
      setup(t);
      t.needsUpdate = true;
      this.context.onTextureLoaded();
    };
    const onError = () => console.warn(`texture failed: ${path}`);
    let tex: THREE.Texture;
    if (ext === 'tga') tex = new TGALoader().load(url, onLoad, undefined, onError);
    else if (ext === 'dds') tex = new DDSLoader().load(url, onLoad, undefined, onError);
    else tex = new THREE.TextureLoader().load(url, onLoad, undefined, onError);
    setup(tex);
    return tex;
  }
}
