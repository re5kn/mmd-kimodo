import type { Vec3 } from '../props/props';
import { NumberField } from './NumberField';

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
