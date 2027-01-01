import { useId } from 'react';
import type { ModelDto } from '../api/types';
import { attachShortcuts, hasBone } from '../props/attach';
import type { Prop } from '../props/props';
import { VectorField } from './VectorField';

interface Props {
  prop: Prop;
  /** The main model, whose bones props can follow. */
  main: ModelDto | null;
  /** Bone name, or null for the world. */
  onAttach: (bone: string | null) => void;
  onHold: (hold: Prop['hold']) => void;
}

/** What a prop is attached to and by which of its points it is held (Issue #37). */
export function PropAttach({ prop, main, onAttach, onHold }: Props) {
  const listId = useId();
  const ownBones = prop.model.bones;
  const heldBone = ownBones.findIndex((b) => b.position.every((v, i) => Math.abs(v - prop.hold[i]) < 1e-4));
  const shortcuts = main ? attachShortcuts(main) : [];
  return (
    <>
      <div className="attach-buttons" role="radiogroup" aria-label="付け先">
        {[{ label: 'ワールド', bone: null as string | null, missing: false }, ...shortcuts.map((s) => ({ ...s, missing: s.bone === null }))].map((s) => {
          const active = !s.missing && prop.attach === s.bone;
          return (
            <button
              key={s.label}
              role="radio"
              aria-checked={active}
              className={active ? 'active' : undefined}
              disabled={s.missing}
              title={s.missing ? 'このモデルには対応するボーンがありません' : s.bone ?? 'ボーンに付けず、位置を固定します'}
              onClick={() => onAttach(s.bone)}
            >
              {s.label}
            </button>
          );
        })}
      </div>
      {main && (
        <label className="vector-field wide">
          <span>ボーン</span>
          <input
            // Typing searches the list; the bone changes once a whole name is entered.
            key={prop.attach ?? ''}
            type="text"
            list={listId}
            placeholder="名前で検索"
            defaultValue={prop.attach ?? ''}
            onChange={(e) => hasBone(main, e.target.value) && onAttach(e.target.value)}
            onBlur={(e) => (e.target.value = prop.attach ?? '')}
          />
          <datalist id={listId}>{main.bones.map((b, i) => <option key={i} value={b.name} />)}</datalist>
        </label>
      )}
      <label className="vector-field wide">
        <span>持つ点</span>
        <select value={heldBone} onChange={(e) => { const b = ownBones[Number(e.target.value)]; if (b) onHold([b.position[0], b.position[1], b.position[2]]); }}>
          {heldBone < 0 && <option value={-1}>座標で指定</option>}
          {ownBones.map((b, i) => <option key={i} value={i}>{b.name}</option>)}
        </select>
      </label>
      <VectorField label="持つ点の座標" value={prop.hold} onChange={onHold} />
    </>
  );
}
