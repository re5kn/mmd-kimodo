import { useRef } from 'react';
import type { Prop, Vec3 } from '../props/props';
import { missingTexturePaths } from '../viewer/sharedToons';
import { NumberField } from './NumberField';

interface Props {
  props: readonly Prop[];
  busy: boolean;
  onAddFiles: (list: FileList | null) => void;
  /** Loads another model file of the prop's folder or ZIP. */
  onSelectFile: (prop: Prop, path: string) => void;
  onChange: (id: string, patch: Partial<Prop>) => void;
  onDuplicate: (id: string) => void;
  onDelete: (id: string) => void;
}

/** Sidebar section: the props (Issue #36), each with its name, visibility and placement. */
export function PropsSection(p: Props) {
  const files = useRef<HTMLInputElement>(null);
  const folder = useRef<HTMLInputElement>(null);
  const onFiles = (e: React.ChangeEvent<HTMLInputElement>) => {
    p.onAddFiles(e.target.files);
    e.target.value = '';
  };

  return (
    <section>
      <h2>小物</h2>
      <button onClick={() => files.current?.click()} disabled={p.busy}>
        小物を追加（GLB / PMX / ZIP）
      </button>
      <button onClick={() => folder.current?.click()} disabled={p.busy}>
        小物をフォルダから追加
      </button>
      <input
        ref={files}
        type="file"
        accept=".glb,.pmx,.zip,.png,.jpg,.jpeg,.bmp,.tga,.gif,.spa,.sph,.dds"
        multiple
        hidden
        data-testid="prop-files"
        onChange={onFiles}
      />
      <input
        ref={folder}
        type="file"
        hidden
        // @ts-expect-error non-standard attribute for folder selection
        webkitdirectory=""
        onChange={onFiles}
      />
      {p.props.length > 0 && (
        <ul className="prop-list">
          {p.props.map((prop) => (
            <li key={prop.id}>
              <PropRow prop={prop} {...p} />
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}

function PropRow({ prop, busy, onSelectFile, onChange, onDuplicate, onDelete }: { prop: Prop } & Omit<Props, 'props' | 'onAddFiles'>) {
  const set = (patch: Partial<Prop>) => onChange(prop.id, patch);
  const { model } = prop;
  const missing = missingTexturePaths(model.textures);
  return (
    <>
      <div className="prop-head">
        <input type="checkbox" aria-label={`${prop.name} を表示`} title="表示" checked={prop.visible} onChange={(e) => set({ visible: e.target.checked })} />
        <input type="text" aria-label="小物の名前" title={model.comment || model.pmxPath} value={prop.name} onChange={(e) => set({ name: e.target.value })} />
        <button title="同じ小物をもう 1 つ置く" onClick={() => onDuplicate(prop.id)}>複製</button>
        <button title="この小物を外す" onClick={() => onDelete(prop.id)}>削除</button>
      </div>
      <details>
        <summary>配置</summary>
        {model.pmxCandidates.length > 1 && (
          <label className="field">
            ファイルを選択
            <select value={model.pmxPath} onChange={(e) => onSelectFile(prop, e.target.value)} disabled={busy}>
              {model.pmxCandidates.map((c) => <option key={c} value={c}>{c}</option>)}
            </select>
          </label>
        )}
        <VectorField label="位置" value={prop.position} onChange={(position) => set({ position })} />
        <VectorField label="回転（度）" value={prop.rotation} step={5} onChange={(rotation) => set({ rotation })} />
        <div className="vector-field">
          <span>拡大率</span>
          <NumberField label="拡大率" value={prop.scale} above={0} onChange={(scale) => set({ scale })} />
        </div>
      </details>
      {missing.length > 0 && <p className="hint" title={missing.join('\n')}>テクスチャが {missing.length} 件見つかりません</p>}
    </>
  );
}

const AXES = ['X', 'Y', 'Z'] as const;

export function VectorField({ label, value, step, onChange }: { label: string; value: Vec3; step?: number; onChange: (v: Vec3) => void }) {
  return (
    <div className="vector-field">
      <span>{label}</span>
      {AXES.map((axis, i) => (
        <NumberField
          key={axis}
          label={`${label} ${axis}`}
          value={value[i]}
          step={step}
          onChange={(v) => onChange(value.map((old, k) => (k === i ? v : old)) as unknown as Vec3)}
        />
      ))}
    </div>
  );
}
