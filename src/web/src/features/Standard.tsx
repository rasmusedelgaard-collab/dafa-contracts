// The DAFA standard in forms (December 2026): the live check, the flags and the reasons.
import { useEffect, useMemo, useState } from 'react';
import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { useApi } from '../app/context';
import type { Deviation } from '../api/types';
import { Field, Pill, Skeleton, Textarea } from '../components';
import type { Tone } from '../lib/format';
import { draftToCheck, isOutside, REASON_MISSING, reasonKey } from '../lib/standard';
import type { ContractDraft, DraftErrors } from '../lib/validation';

const SEVERITY_TONE: Record<Deviation['severity'], Tone> = { High: 'red', Medium: 'amber', Low: 'blue', None: 'green' };

/** Severity of a value outside the standard, or why there is none. */
export function DeviationPill({ item: d }: { item: Deviation }) {
  if (d.result === 'NotStated') return <Pill tone="gray">Not stated</Pill>;
  if (d.result === 'Check') return <Pill tone="gray">Check</Pill>;
  return <Pill tone={SEVERITY_TONE[d.severity]}>{d.severity === 'None' ? 'OK' : d.severity}</Pill>;
}

export interface StandardCheckState {
  items: Deviation[];
  loading: boolean;
  /** The items belong to an earlier version of the form. */
  stale: boolean;
}

/** Checks the form against the DAFA standard shortly after each change. */
// eslint-disable-next-line react-refresh/only-export-components
export function useStandardCheck(draft: ContractDraft, enabled = true): StandardCheckState {
  const api = useApi();
  // Only the values that are checked count, so typing a title or a reason does not start a new check.
  const key = JSON.stringify(draftToCheck(draft));
  const [settled, setSettled] = useState(key);
  useEffect(() => {
    const t = window.setTimeout(() => setSettled(key), 300);
    return () => window.clearTimeout(t);
  }, [key]);
  const input = useMemo(() => JSON.parse(settled) as ReturnType<typeof draftToCheck>, [settled]);
  const on = enabled && !!input.typeId;
  const q = useQuery({ queryKey: ['standard-check', settled], queryFn: () => api.checkStandard(input), enabled: on, placeholderData: keepPreviousData, staleTime: 30_000 });
  return { items: on ? (q.data ?? []) : [], loading: on && q.isLoading, stale: key !== settled || (on && q.isPlaceholderData) };
}

/** "Within the standard" on one line, so the flags stand out. */
export function WithinLine({ items, wide }: { items: Deviation[]; wide?: boolean }) {
  if (items.length === 0) return null;
  return (
    <div className={`deviation${wide ? ' deviation--wide' : ''}`}>
      <Pill tone="green">OK</Pill>
      <span className="kv">
        <span className="kv__k">Within the standard: {items.map((d) => d.text).join(' · ')}</span>
      </span>
    </div>
  );
}

/** The flags of a document that is being filled in, with a field for the reason where one is needed. */
export function StandardFlags({ items, loading, reasons, errors, onReason, hasType = true }: { items: Deviation[]; loading?: boolean; reasons: Readonly<Record<string, string>>; errors?: DraftErrors; onReason: (field: string, reason: string) => void; hasType?: boolean }) {
  if (!hasType) return <p className="secondary">Choose a document type to see how the document compares.</p>;
  if (loading) return <Skeleton height={44} radius={12} />;
  if (items.length === 0) return <p className="secondary">No DAFA standard is set for this kind of document.</p>;
  return (
    <div role="group" aria-label="DAFA standard">
      {items
        .filter((d) => d.result !== 'Within')
        .map((d) => (
          <div key={d.field ?? d.text} className="deviation">
            <DeviationPill item={d} />
            <div className="deviation__body">
              <span className="kv">
                <span className="kv__v">{d.text}</span>
                <span className="kv__k">Standard: {d.standard}</span>
                {d.guidance ? <span className="kv__k">{d.guidance}</span> : null}
              </span>
              {isOutside(d) && d.field ? (
                <Field label={`Reason: ${d.text.split(':')[0]?.toLowerCase()}`} optional={!d.reasonRequired} hint="The approver reads this." error={errors?.[reasonKey(d.field)]}>
                  {(p) => <Textarea {...p} rows={2} maxLength={1000} value={reasons[d.field!] ?? ''} onChange={(e) => onReason(d.field!, e.target.value)} />}
                </Field>
              ) : null}
            </div>
          </div>
        ))}
      <WithinLine items={items.filter((d) => d.result === 'Within')} />
    </div>
  );
}

/** Field errors for the reasons that are still missing. */
// eslint-disable-next-line react-refresh/only-export-components
export function reasonErrors(missing: readonly Deviation[]): DraftErrors {
  return Object.fromEntries(missing.map((d) => [reasonKey(d.field!), REASON_MISSING]));
}
