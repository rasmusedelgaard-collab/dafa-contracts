import { useId, useState, type InputHTMLAttributes, type ReactNode, type SelectHTMLAttributes, type TextareaHTMLAttributes } from 'react';

export interface FieldRenderProps {
  id: string;
  'aria-invalid': true | undefined;
  'aria-describedby': string | undefined;
}

export interface FieldProps {
  label: string;
  /** Marks the label "(optional)". Required fields are the default and are not marked. */
  optional?: boolean;
  error?: string;
  hint?: string;
  /** Explanation behind a "?" button next to the label (December 2026). */
  help?: string;
  /** Shown next to the label, e.g. a "Suggested" pill. */
  tag?: ReactNode;
  /** Shown to the right of the control, e.g. an accept button. */
  after?: ReactNode;
  className?: string;
  children: (props: FieldRenderProps) => ReactNode;
}

/**
 * A "?" button that shows a short explanation of a field below its label. Click or tap toggles it,
 * Escape closes it; the text is announced through aria-controls and stays in the page flow, so it is
 * never clipped by a dialog or the edge of the screen.
 */
export function HelpTip({ label, text }: { label: string; text: string }) {
  const id = useId();
  const [open, setOpen] = useState(false);
  return (
    <>
      <button
        type="button"
        className={`help-tip${open ? ' help-tip--open' : ''}`}
        aria-label={`About ${label}`}
        aria-expanded={open}
        aria-controls={id}
        onClick={() => setOpen((o) => !o)}
        onKeyDown={(e) => {
          if (e.key === 'Escape' && open) {
            e.stopPropagation();
            setOpen(false);
          }
        }}
      >
        ?
      </button>
      <span id={id} className="field__help" role="note" hidden={!open}>
        {text}
      </span>
    </>
  );
}

/** Label + control + hint/error, wired with ids so screen readers announce the error. */
export function Field({ label, optional, error, hint, help, tag, after, className, children }: FieldProps) {
  const id = useId();
  const errorId = `${id}-error`;
  const hintId = `${id}-hint`;
  const describedBy = [error && errorId, hint && hintId].filter(Boolean).join(' ') || undefined;
  return (
    <div className={`field${className ? ` ${className}` : ''}`}>
      <div className="field__top">
        <label className="field__label" htmlFor={id}>
          {label}
          {optional ? <span className="field__optional"> (optional)</span> : null}
        </label>
        {help ? <HelpTip label={label} text={help} /> : null}
        {tag}
      </div>
      <div className="field__row">
        {children({ id, 'aria-invalid': error ? true : undefined, 'aria-describedby': describedBy })}
        {after}
      </div>
      {error ? (
        <span className="field__error" id={errorId} role="alert">
          {error}
        </span>
      ) : null}
      {hint ? (
        <span className="field__hint" id={hintId}>
          {hint}
        </span>
      ) : null}
    </div>
  );
}

function stateClass(base: string, invalid: unknown, suggested?: boolean, className?: string): string {
  return [base, invalid ? `${base}--invalid` : '', suggested ? `${base}--suggested` : '', className ?? ''].filter(Boolean).join(' ');
}

export function TextInput({ suggested, className, ...rest }: InputHTMLAttributes<HTMLInputElement> & { suggested?: boolean }) {
  return <input type="text" className={stateClass('input', rest['aria-invalid'], suggested, className)} {...rest} />;
}

export function Textarea({ className, ...rest }: TextareaHTMLAttributes<HTMLTextAreaElement> & { ref?: React.Ref<HTMLTextAreaElement> }) {
  return <textarea className={stateClass('textarea', rest['aria-invalid'], false, className)} {...rest} />;
}

export interface SelectOption {
  value: string;
  label: string;
}

export interface SelectProps extends SelectHTMLAttributes<HTMLSelectElement> {
  options: SelectOption[];
  /** Label of the empty option; omit to have no empty option. */
  placeholder?: string;
  suggested?: boolean;
}

export function Select({ options, placeholder, suggested, className, ...rest }: SelectProps) {
  return (
    <select className={stateClass('select', rest['aria-invalid'], suggested, className)} {...rest}>
      {placeholder !== undefined ? <option value="">{placeholder}</option> : null}
      {options.map((o) => (
        <option key={o.value} value={o.value}>
          {o.label}
        </option>
      ))}
    </select>
  );
}

/** Value of the hidden option a ChipSelect shows when a link or saved view selected several values. */
const MANY = '\u0000many';

/**
 * Pill-shaped filter select: "Entity: All". `value` may be a list (a link or saved view can repeat
 * a parameter): one value selects it, several show "<label>: N selected", and "All" (`''`) can
 * always be chosen to remove the filter.
 */
export function ChipSelect({ label, allLabel = 'All', options, value, onChange }: { label: string; allLabel?: string; options: SelectOption[]; value: string | string[] | undefined; onChange: (value: string) => void }) {
  const values = (Array.isArray(value) ? value : value ? [value] : []).filter((v) => v !== '');
  // Several values, or one the options do not list (an inactive owner, an old link): still shown as a filter.
  const many = values.length > 1 || (values.length === 1 && !options.some((o) => o.value === values[0]));
  const current = many ? MANY : (values[0] ?? '');
  return (
    <select className={`chip${current ? ' chip--on' : ''}`} aria-label={label} value={current} onChange={(e) => (e.target.value === MANY ? undefined : onChange(e.target.value))}>
      <option value="">{`${label}: ${allLabel}`}</option>
      {many ? (
        <option value={MANY} disabled>
          {`${label}: ${values.length} selected`}
        </option>
      ) : null}
      {options.map((o) => (
        <option key={o.value} value={o.value}>
          {o.label}
        </option>
      ))}
    </select>
  );
}
