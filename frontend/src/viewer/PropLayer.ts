import * as THREE from 'three';
import type { ModelDto } from '../api/types';
import { propMatrix, toThreeMatrix, type Prop } from '../props/props';
import type { DisplayPreset } from './displayPresets';
import { ModelResources, type ModelResourceContext } from './ModelResources';
import { cutOutlines } from './outlineCutout';

/**
 * Drawn before / after the main model. MMD materials are blended and write
 * depth, so what lies behind them has to be drawn first: solid props go
 * before the model (its hair or lace may be in front), see-through ones after it.
 */
const BEFORE_MODEL = -0.5;
const AFTER_MODEL = 0.5;

interface Item {
  prop: Prop;
  mesh: THREE.Mesh;
  resources: ModelResources;
}

/** The props of the scene: plain meshes in their rest pose, one per prop. Copies share their resources. */
export class PropLayer {
  readonly group = new THREE.Group();
  private readonly resources = new Map<ModelDto, ModelResources>();
  private items = new Map<string, Item>();
  /** World matrix (PMX) of a bone of the main model, or null when it has none of that name. */
  boneMatrix: (name: string) => THREE.Matrix4 | null = () => null;

  constructor(
    private readonly context: ModelResourceContext,
    private preset: DisplayPreset,
  ) {}

  sync(props: readonly Prop[]): void {
    const next = new Map<string, Item>();
    for (const prop of props) {
      let item = this.items.get(prop.id);
      if (item?.prop.model !== prop.model) {
        if (item) this.group.remove(item.mesh);
        item = this.create(prop);
      }
      item.prop = prop;
      item.mesh.visible = prop.visible;
      next.set(prop.id, item);
    }
    for (const [id, item] of this.items) if (!next.has(id)) this.group.remove(item.mesh);
    this.items = next;
    for (const [model, resources] of this.resources) {
      if (props.some((p) => p.model === model)) continue;
      resources.dispose();
      this.resources.delete(model);
    }
    this.place();
  }

  setPreset(preset: DisplayPreset): void {
    this.preset = preset;
    for (const item of this.items.values()) item.mesh.material = this.materials(item.resources);
  }

  /** Moves every prop to where it belongs: call whenever the main model's pose has changed. */
  place(): void {
    for (const { prop, mesh } of this.items.values()) {
      toThreeMatrix(propMatrix(prop, prop.attach === null ? null : this.boneMatrix(prop.attach)), mesh.matrix);
      mesh.matrixWorldNeedsUpdate = true;
    }
  }

  /** See cutOutlines: call while OutlineEffect has its materials on the meshes. */
  cutOutlines(): void {
    for (const { mesh, resources } of this.items.values()) cutOutlines(mesh.material as THREE.Material[], resources.materialSources);
  }

  /** Corners of the visible props' bounding boxes, in world space. */
  corners(): THREE.Vector3[] {
    const out: THREE.Vector3[] = [];
    for (const { mesh } of this.items.values()) {
      const box = mesh.geometry.boundingBox;
      if (!mesh.visible || !box || box.isEmpty()) continue;
      for (let i = 0; i < 8; i++) {
        out.push(
          new THREE.Vector3(i & 1 ? box.max.x : box.min.x, i & 2 ? box.max.y : box.min.y, i & 4 ? box.max.z : box.min.z).applyMatrix4(mesh.matrix),
        );
      }
    }
    return out;
  }

  dispose(): void {
    this.sync([]);
    this.group.removeFromParent();
  }

  private create(prop: Prop): Item {
    let resources = this.resources.get(prop.model);
    if (!resources) {
      resources = new ModelResources(prop.model, this.context, 'prop');
      resources.geometry.computeBoundingBox();
      this.resources.set(prop.model, resources);
    }
    const mesh = new THREE.Mesh(resources.geometry, this.materials(resources));
    mesh.matrixAutoUpdate = false;
    mesh.castShadow = true;
    mesh.receiveShadow = true;
    mesh.renderOrder = resources.materialSources.some((m) => m.diffuse[3] > 0 && m.diffuse[3] < 1) ? AFTER_MODEL : BEFORE_MODEL;
    this.group.add(mesh);
    return { prop, mesh, resources };
  }

  /** A list per mesh: OutlineEffect swaps the entries of each mesh's list while it draws. */
  private materials(resources: ModelResources): THREE.Material[] {
    return [...resources.materialsFor(this.preset)];
  }
}
