import { useState } from 'react';

interface Props {
  label: string;
  value: number;
  step?: number;
  /** Values below or equal to this are not taken over. */
  above?: number;
  onChange: (value: number) => void;
}

const format = (v: number) => String(Math.round(v * 1e4) / 1e4);

/** Number input that lets half-typed values ("-", "0.") stand while it has the focus. */
export function NumberField({ label, value, step = 0.1, above = -Infinity, onChange }: Props) {
  const [text, setText] = useState<string | null>(null);
  return (
    <input
      type="number"
      className="number-field"
      aria-label={label}
      title={label}
      step={step}
      value={text ?? format(value)}
      onFocus={(e) => setText(e.target.value)}
      onBlur={() => setText(null)}
      onChange={(e) => {
        setText(e.target.value);
        const v = Number(e.target.value);
        if (e.target.value.trim() !== '' && Number.isFinite(v) && v > above) onChange(v);
      }}
    />
  );
}
