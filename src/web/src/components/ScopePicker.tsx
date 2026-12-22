/**
 * Multiple choice (December 2026): tick any number of contract types, departments or other items. Nothing ticked, or "All", means every one.
 */
export function ScopePicker({ legend, allLabel, items, value, error, hint, onChange }: { legend: string; allLabel: string; items: { id: string; name: string }[]; value: string[]; error?: string; hint?: string; onChange: (ids: string[]) => void }) {
  const toggle = (id: string, on: boolean) => onChange(on ? [...value, id] : value.filter((x) => x !== id));
  return (
    <fieldset className="field fieldset-plain">
      <legend className="field__label">{legend}</legend>
      <div className="scope-picker">
        <label className="check">
          <input type="checkbox" checked={value.length === 0} onChange={(e) => e.target.checked && onChange([])} />
          {allLabel}
        </label>
        {items.map((it) => (
          <label key={it.id} className="check">
            <input type="checkbox" checked={value.includes(it.id)} onChange={(e) => toggle(it.id, e.target.checked)} />
            {it.name}
          </label>
        ))}
      </div>
      <span className="field__hint">{hint ?? (value.length === 0 ? `Applies to ${allLabel.toLowerCase()}.` : `Applies to ${value.length} of ${items.length}.`)}</span>
      {error ? (
        <span className="field__error" role="alert">
          {error}
        </span>
      ) : null}
    </fieldset>
  );
}
