// Manage > Data control: how the compared values are grouped, filtered and put into words.
import type { DataControlCheck, DataControlField, DataControlItem } from '../api/types';
import { formatNumber } from './displayFormat';
import { plural } from './format';

/** What a value calls for. Low deviations count with Medium: both are for review. */
export type Bucket = 'high' | 'medium' | 'gap' | 'within';
/** A document takes the most serious bucket of its values; `none` = no rule covers it. */
export type Level = Bucket | 'none';

export const BUCKETS: readonly Bucket[] = ['high', 'medium', 'gap', 'within'];
export const LEVELS: readonly Level[] = [...BUCKETS, 'none'];

export function bucketOf(c: Pick<DataControlCheck, 'result' | 'severity'>): Bucket {
  if (c.result === 'Within') return 'within';
  if (c.result !== 'Outside') return 'gap';
  return c.severity === 'High' ? 'high' : 'medium';
}

export function levelOf(item: Pick<DataControlItem, 'checks'>): Level {
  const found = item.checks.map(bucketOf);
  return BUCKETS.find((b) => found.includes(b)) ?? 'none';
}

export type FollowUpState = 'none' | 'open' | 'overdue' | 'done';
export const followUpState = (i: DataControlItem): FollowUpState => (!i.followUp ? 'none' : i.followUp.done ? 'done' : i.followUp.overdue ? 'overdue' : 'open');

export interface ControlFilter {
  level?: Level;
  /** One value: the field and what it calls for. */
  term?: { field: string; bucket: Bucket };
  entity?: string;
  department?: string;
  owner?: string;
  side?: string;
  type?: string;
  status?: string;
  followUp?: FollowUpState;
  missing?: boolean;
  q?: string;
}

const TESTS: { [K in keyof ControlFilter]-?: (i: DataControlItem, v: NonNullable<ControlFilter[K]>) => boolean } = {
  level: (i, v) => levelOf(i) === v,
  term: (i, v) => i.checks.some((c) => c.field === v.field && bucketOf(c) === v.bucket),
  entity: (i, v) => i.entityId === v,
  department: (i, v) => i.departmentId === v,
  owner: (i, v) => i.ownerId === v,
  side: (i, v) => i.side === v,
  type: (i, v) => i.typeId === v,
  status: (i, v) => i.status === v,
  // An overdue follow-up is still open.
  followUp: (i, v) => followUpState(i) === v || (v === 'open' && followUpState(i) === 'overdue'),
  missing: (i) => i.missingData.length > 0,
  q: (i, v) => {
    const text = `${i.title} ${i.contractNo} ${i.counterparty} ${i.ownerName}`.toLowerCase();
    return v.toLowerCase().split(/\s+/).every((w) => text.includes(w));
  },
};

/** The documents left by every filter except the skipped ones, so that each picture keeps showing its own alternatives. */
export function applyFilter(items: readonly DataControlItem[], filter: ControlFilter, skip: readonly (keyof ControlFilter)[] = []): DataControlItem[] {
  const active = (Object.keys(TESTS) as (keyof ControlFilter)[]).filter((k) => filter[k] && !skip.includes(k));
  return items.filter((i) => active.every((k) => (TESTS[k] as (i: DataControlItem, v: unknown) => boolean)(i, filter[k])));
}

export type GroupBy = 'entity' | 'department' | 'owner';

export interface ControlGroup {
  id: string;
  name: string;
  documents: number;
  terms: number;
  parts: Record<Exclude<Bucket, 'within'>, number>;
}

/** Terms that differ or lack a value, per legal entity, department or owner; the most first. */
export function groupGaps(items: readonly DataControlItem[], by: GroupBy, term?: ControlFilter['term']): ControlGroup[] {
  const groups = new Map<string, ControlGroup>();
  for (const i of items) {
    const [id, name] = by === 'entity' ? [i.entityId, i.entityName] : by === 'department' ? [i.departmentId, i.departmentName] : [i.ownerId, i.ownerName];
    const found = i.checks.map((c) => ({ field: c.field, bucket: bucketOf(c) })).filter((c) => c.bucket !== 'within' && (!term || (c.field === term.field && c.bucket === term.bucket)));
    if (found.length === 0) continue;
    const g = groups.get(id) ?? { id, name: name || 'Unknown', documents: 0, terms: 0, parts: { high: 0, medium: 0, gap: 0 } };
    g.documents += 1;
    g.terms += found.length;
    for (const f of found) g.parts[f.bucket as keyof ControlGroup['parts']] += 1;
    groups.set(id, g);
  }
  return [...groups.values()].sort((a, b) => b.terms - a.terms || a.name.localeCompare(b.name));
}

/** Fields that are a length of time: "shorter" and "longer" instead of "below" and "above". */
const TIME = new Set(['paymentTerms', 'noticePeriodDays', 'renewalMonths', 'contractMonths']);

/** "15 days shorter than the standard": what is wrong with a value, in plain words. */
export function sentence(c: DataControlCheck, field: Pick<DataControlField, 'unit'> | undefined): string {
  if (c.result === 'Within') return 'within the standard';
  if (!c.value) return 'not stated';
  if (c.result === 'Check') return 'cannot be compared with the standard';
  const below = c.min !== null && c.number !== null && c.number < c.min;
  const limit = below ? c.min : c.max;
  if (c.number === null || limit === null || c.number === limit) return 'differs from the standard';
  const by = Math.round(Math.abs(c.number - limit) * 10) / 10;
  const unit = field?.unit.split(' ')[0]?.replace(/s$/, '');
  const amount = !unit ? formatNumber(by, 1) : by === 1 ? plural(1, unit) : `${formatNumber(by, 1)} ${unit}s`;
  const way = TIME.has(c.field) ? (below ? 'shorter than' : 'longer than') : below ? 'below' : 'above';
  return `${amount} ${way} the standard`;
}

export interface GaugeShape {
  /** Positions in percent of the scale. */
  value: number;
  from: number;
  to: number;
  /** Where the label of the standard goes, and its text ("60", "30–60"). */
  at: number;
  limit: string;
}

/** Where a number and the standard sit on one scale; null when they are not numbers. */
export function gaugeOf(c: DataControlCheck): GaugeShape | null {
  if (c.number === null || (c.min === null && c.max === null)) return null;
  const top = Math.max(c.number, c.min ?? 0, c.max ?? 0) * 1.3;
  if (top <= 0 || c.number < 0) return null;
  const pct = (n: number) => Math.round((1000 * n) / top) / 10;
  const from = pct(c.min ?? 0);
  const to = c.max === null ? 100 : pct(c.max);
  return {
    value: pct(c.number),
    from,
    to,
    at: c.min !== null && c.max !== null ? (from + to) / 2 : c.min !== null ? from : to,
    limit: [c.min, c.max].filter((n) => n !== null).map((n) => formatNumber(n, 1)).join('–'),
  };
}
