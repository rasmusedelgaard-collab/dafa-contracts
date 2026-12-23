// The DAFA standard in the mock (December 2026): the same rules, choice of rule and comparison as
// the API's StandardCheck and StandardRuleService.
import { describeStandard, operatorsOf, standardFields, type StandardField } from '../../lib/standard';
import { fieldsForType, isEmptyValue } from '../../lib/customFields';
import type { ContractInput, CustomFieldValue, Deviation, Id, StandardRule, StandardRuleInput } from '../types';
import { newId, type ContractRec, type Db } from './db';
import { paymentTermsOf } from './paymentTerms';
import { conflict, invalid, invalidFields, notFound } from './problems';

const byId = <T extends { id: Id }>(list: T[], id: Id): T | undefined => list.find((x) => x.id === id);

export type StandardRuleRec = Omit<StandardRule, 'fieldLabel' | 'standard'>;
export interface StoredReason {
  field: string;
  value: string;
  reason: string;
}

const seed = (rule: Partial<StandardRuleRec> & Pick<StandardRuleRec, 'field' | 'operator' | 'severity'>): StandardRuleRec => ({
  id: newId(), minValue: null, maxValue: null, values: [], side: null, typeId: null, entityId: null, departmentId: null, reasonRequired: true, description: null, guidance: null, isActive: true, ...rule,
});

/** The starting rules, as the API seeds them (limits are proposals until Legal confirms them). */
export function standardRulesOf(db: Db): StandardRuleRec[] {
  db.standardRules ??= [
    seed({ field: 'paymentTerms', operator: 'AtLeast', minValue: 60, side: 'Buy', severity: 'High', guidance: 'Some countries limit long payment terms by law. Ask Legal if you are in doubt.' }),
    seed({ field: 'paymentTerms', operator: 'AtMost', maxValue: 30, side: 'Sell', severity: 'High' }),
    seed({ field: 'renewalMonths', operator: 'AtMost', maxValue: 12, severity: 'Medium' }),
    seed({ field: 'liabilityCapMonths', operator: 'AtLeast', minValue: 12, side: 'Buy', severity: 'High' }),
    seed({ field: 'governingLaw', operator: 'Contains', values: ['Danish', 'Denmark', 'dansk', 'Danmark', 'dänisch', 'Dänemark', 'duńsk', 'Dania', 'danese', 'Danimarca'], severity: 'Medium', description: 'Danish law' }),
    seed({ field: 'priceAdjustment', operator: 'Contains', values: ['index', 'indeks', 'indice', 'indicizza', 'wskaźnik', 'CPI'], side: 'Buy', severity: 'Medium', description: 'Follows a published index' }),
  ];
  return db.standardRules;
}

/** What the check reads: a stored document or the values of a form. */
export type Checked = Partial<Omit<ContractInput, 'changeOfControl' | 'deviationReasons'>> & { changeOfControl?: boolean | null; openEnded?: boolean };

interface Value {
  display: string | null;
  number?: number | null;
  yesNo?: boolean | null;
  aboveAnyLimit?: boolean;
}

/** Length of a term in months, with one decimal: 1 January to 31 December is 12. */
export function monthsBetween(start: string, end: string): number {
  const at = (iso: string) => new Date(`${iso}T00:00:00Z`);
  const from = at(start);
  const after = new Date(at(end).getTime() + 86_400_000);
  const plus = (n: number) => {
    const last = new Date(Date.UTC(from.getUTCFullYear(), from.getUTCMonth() + n + 1, 0)).getUTCDate();
    return new Date(Date.UTC(from.getUTCFullYear(), from.getUTCMonth() + n, Math.min(from.getUTCDate(), last)));
  };
  let whole = (after.getUTCFullYear() - from.getUTCFullYear()) * 12 + after.getUTCMonth() - from.getUTCMonth();
  if (plus(whole) > after) whole -= 1;
  const rest = (after.getTime() - plus(whole).getTime()) / (plus(whole + 1).getTime() - plus(whole).getTime());
  return Math.round((whole + rest) * 10) / 10;
}

function paymentDays(db: Db, text: string | null | undefined): number | null {
  if (!text?.trim()) return null;
  const term = paymentTermsOf(db).find((t) => t.name.trim().toLowerCase() === text.trim().toLowerCase());
  if (term) return term.days;
  const plain = /^\s*(?:net\s+)?(\d{1,4})\s+days(?:\s+net)?\s*$/i.exec(text);
  return plain ? Number(plain[1]) : null;
}

function valuesOf(db: Db, d: Checked): Record<string, Value | null> {
  const count = (n: number | null | undefined, unit: string): Value => (n === null || n === undefined ? { display: null } : { display: `${n} ${unit}`, number: n });
  const openEnded = d.openEnded ?? false;
  const months = !openEnded && d.startDate && d.endDate && d.endDate >= d.startDate ? monthsBetween(d.startDate, d.endDate) : null;
  return {
    paymentTerms: { display: d.paymentTerms ?? null, number: paymentDays(db, d.paymentTerms) },
    noticePeriodDays: count(d.noticePeriodDays, 'days'),
    renewalMonths: d.autoRenew ? count(d.renewalMonths, 'months') : null,
    contractMonths: openEnded ? { display: 'Open-ended', aboveAnyLimit: true } : months === null ? null : count(months, 'months'),
    // A cap that is only stated in words cannot be compared, but it is stated.
    liabilityCapMonths: d.liabilityCapMonths === null || d.liabilityCapMonths === undefined ? { display: d.liabilityCap ?? null } : count(d.liabilityCapMonths, 'months of fees'),
    governingLaw: { display: d.governingLaw ?? null },
    priceAdjustment: { display: d.priceAdjustment ?? null },
    changeOfControl: { display: d.changeOfControl === null || d.changeOfControl === undefined ? null : d.changeOfControl ? 'Yes' : 'No', yesNo: d.changeOfControl ?? null },
  };
}

function customValue(v: CustomFieldValue | undefined): Value {
  if (isEmptyValue(v)) return { display: null };
  if (typeof v === 'boolean') return { display: v ? 'Yes' : 'No', yesNo: v };
  if (typeof v === 'number') return { display: String(v), number: v };
  return { display: typeof v === 'string' ? v : null };
}

function compare(rule: StandardRuleRec, v: Value): NonNullable<Deviation['result']> {
  if (!v.display?.trim()) return rule.operator === 'Stated' ? 'Outside' : 'NotStated';
  const text = v.display.trim().toLowerCase();
  let ok: boolean;
  switch (rule.operator) {
    case 'Stated':
      return 'Within';
    case 'Contains':
      ok = rule.values.some((w) => text.includes(w.toLowerCase()));
      break;
    case 'OneOf':
      ok = rule.values.some((w) => w.toLowerCase() === text);
      break;
    case 'YesNo':
      if (v.yesNo === null || v.yesNo === undefined) return 'Check';
      ok = v.yesNo === rule.values.includes('yes');
      break;
    default:
      if (v.aboveAnyLimit) return rule.operator === 'AtLeast' ? 'Within' : 'Outside';
      if (v.number === null || v.number === undefined) return 'Check';
      ok = (rule.operator === 'AtMost' || v.number >= (rule.minValue ?? 0)) && (rule.operator === 'AtLeast' || v.number <= (rule.maxValue ?? 0));
  }
  return ok ? 'Within' : 'Outside';
}

export interface Limits {
  number: number | null;
  min: number | null;
  max: number | null;
}

function evaluate(rule: StandardRuleRec, field: StandardField, v: Value): Deviation {
  const result = compare(rule, v);
  const value = v.display?.trim() ?? '';
  return {
    severity: result === 'Within' ? 'None' : rule.severity,
    text: !value ? `${field.label} not stated` : `${field.label}: ${value}${result === 'Check' ? ' (cannot be compared with the standard)' : ''}`,
    standard: describeStandard(rule, field),
    field: rule.field,
    result,
    value,
    reasonRequired: result === 'Outside' && rule.reasonRequired,
    guidance: result === 'Within' ? null : rule.guidance,
  };
}

const SEVERITY_RANK = { High: 0, Medium: 1, Low: 2, None: 3 } as const;
const rank = (d: Deviation) => (d.result === 'Outside' ? SEVERITY_RANK[d.severity] : d.result === 'Check' ? 10 : d.result === 'NotStated' ? 11 : 12);

/** One rule per field: most criteria first; on a tie legal entity, then document type, then department. */
function pick(db: Db, d: Checked): StandardRuleRec[] {
  const side = db.contractTypes.find((t) => t.id === d.typeId)?.side ?? 'Buy';
  const criteria = (r: StandardRuleRec) => (r.entityId ? 1 : 0) + (r.typeId ? 2 : r.side ? 1 : 0) + (r.departmentId ? 1 : 0);
  const best = new Map<string, StandardRuleRec>();
  for (const r of standardRulesOf(db)) {
    if (!r.isActive || (r.typeId ? r.typeId !== d.typeId : r.side && r.side !== side) || (r.entityId && r.entityId !== d.entityId) || (r.departmentId && r.departmentId !== d.departmentId)) continue;
    const old = best.get(r.field);
    const order = old && (criteria(r) - criteria(old) || Number(!!r.entityId) - Number(!!old.entityId) || Number(!!r.typeId) - Number(!!old.typeId) || Number(!!r.departmentId) - Number(!!old.departmentId));
    if (!old || (order ?? 0) > 0) best.set(r.field, r);
  }
  return [...best.values()];
}

function allValues(db: Db, d: Checked): Record<string, Value | null> {
  const values = valuesOf(db, d);
  for (const def of d.typeId ? fieldsForType(db.customFields, d.typeId, d.departmentId) : []) values[`cf.${def.key}`] = customValue(d.customFields?.[def.key]);
  return values;
}

/** The compared values as shown: '' = empty, null = the field does not apply. */
export function shownValues(db: Db, c: ContractRec, keys: string[]): Record<string, string | null> {
  const values = allValues(db, { ...c, openEnded: c.endDate === null });
  return Object.fromEntries(keys.map((k) => [k, values[k] ? (values[k].display?.trim() ?? '') : null]));
}

export const checkStandard = (db: Db, d: Checked): Deviation[] => checkWithLimits(db, d).map((c) => c.deviation);

/** The same with the compared number and the limits of the rule. */
export function checkWithLimits(db: Db, d: Checked): { deviation: Deviation; limits: Limits }[] {
  if (!d.typeId) return [];
  const fields = standardFields(db.customFields.filter((f) => f.isActive));
  const values = allValues(db, d);
  return pick(db, d)
    .flatMap((rule) => {
      const field = fields.find((f) => f.key === rule.field);
      const value = values[rule.field];
      if (!field || !value) return [];
      const min = rule.operator === 'AtLeast' || rule.operator === 'Between' ? rule.minValue : null;
      const max = rule.operator === 'AtMost' || rule.operator === 'Between' ? rule.maxValue : null;
      return [{ deviation: evaluate(rule, field, value), limits: { number: value.number ?? null, min, max } }];
    })
    .sort((a, b) => rank(a.deviation) - rank(b.deviation) || a.deviation.text.localeCompare(b.deviation.text));
}

/** The live result of a draft with its reasons. A reason only counts for the value it was given for. */
export function checkDraft(db: Db, c: ContractRec): Deviation[] {
  return checkStandard(db, { ...c, openEnded: c.endDate === null }).map((d) => {
    const reason = d.result === 'Outside' ? c.deviationReasons?.find((r) => r.field === d.field && r.value === d.value)?.reason : undefined;
    return reason ? { ...d, reason } : d;
  });
}

/** Stores the given reasons (by field) on the document and returns the result with them. */
export function applyReasons(db: Db, c: ContractRec, given: Record<string, string> | undefined): Deviation[] {
  const items = checkDraft(db, c).map((d) => {
    const text = d.result === 'Outside' && d.field ? given?.[d.field] : undefined;
    if (text === undefined) return d;
    if (text.trim().length > 1000) throw invalid('The reason can be at most 1000 characters.', { [`deviationReasons.${d.field}`]: ['The reason can be at most 1000 characters.'] });
    return { ...d, reason: text.trim() || null };
  });
  c.deviationReasons = items.filter((d) => d.reason).map((d) => ({ field: d.field!, value: d.value ?? '', reason: d.reason! }));
  return items;
}

const FIELD_OF_CHANGE: Record<string, string> = { autoRenew: 'renewalMonths', startDate: 'contractMonths', endDate: 'contractMonths', liabilityCap: 'liabilityCapMonths' };

/** After submission the stored result stays; a new value that is not within the standard is added, marked as entered later. */
export function addLaterChanges(db: Db, c: ContractRec, changedFields: string[]): void {
  if (c.status === 'Draft' || changedFields.length === 0) return;
  const all = changedFields.some((f) => ['typeId', 'entityId', 'departmentId'].includes(f));
  const changed = new Set(changedFields.map((f) => FIELD_OF_CHANGE[f] ?? f));
  const fresh = checkStandard(db, { ...c, openEnded: c.endDate === null }).filter((d) => all || changed.has(d.field ?? ''));
  const added = fresh.filter((d) => (d.result === 'Outside' || d.result === 'Check') && !c.deviations.some((s) => !s.laterChange && s.field === d.field && s.value === d.value && s.result === d.result));
  const kept = c.deviations.filter((s) => !(s.laterChange && fresh.some((d) => d.field === s.field)));
  c.deviations = [...added.map((d) => ({ ...d, laterChange: true, reasonRequired: false })), ...kept];
}

// ---------- administration ----------

export function toStandardRule(db: Db, r: StandardRuleRec): StandardRule {
  const field = standardFields(db.customFields).find((f) => f.key === r.field);
  return { ...structuredClone(r), fieldLabel: field?.label ?? r.field, standard: field ? describeStandard(r, field) : 'The field no longer exists' };
}

export function listStandardRules(db: Db): StandardRule[] {
  const order = standardFields(db.customFields).map((f) => f.key);
  return standardRulesOf(db)
    .map((r) => toStandardRule(db, r))
    .sort((a, b) => order.indexOf(a.field) - order.indexOf(b.field));
}

export function saveStandardRule(db: Db, input: StandardRuleInput, id?: Id): StandardRule {
  const rules = standardRulesOf(db);
  const rec = id ? byId(rules, id) : undefined;
  if (id && !rec) throw notFound('Rule');
  const field = standardFields(db.customFields).find((f) => f.key === input.field);
  if (!field) throw invalid('Choose a field.', { field: ['Choose a field.'] });
  if (!operatorsOf(field.kind).includes(input.operator)) throw invalid('Choose a limit that fits the field.', { operator: ['Choose a limit that fits the field.'] });
  const errors: Record<string, string[]> = {};
  const usesMin = input.operator === 'AtLeast' || input.operator === 'Between';
  const usesMax = input.operator === 'AtMost' || input.operator === 'Between';
  const bad = (n: number | null | undefined) => typeof n !== 'number' || !Number.isFinite(n) || n < 0;
  if (usesMin && bad(input.minValue)) errors.minValue = ['Enter a number of 0 or more.'];
  if (usesMax && bad(input.maxValue)) errors.maxValue = ['Enter a number of 0 or more.'];
  if (input.operator === 'Between' && !errors.minValue && !errors.maxValue && input.minValue! > input.maxValue!) errors.maxValue = ['The upper limit must not be below the lower limit.'];
  const usesValues = input.operator === 'OneOf' || input.operator === 'Contains' || input.operator === 'YesNo';
  const values = usesValues ? [...new Set((input.values ?? []).map((v) => v.trim()).filter(Boolean))] : [];
  if (usesValues && values.length === 0) errors.values = [input.operator === 'Contains' ? 'Enter at least one word.' : input.operator === 'YesNo' ? 'Choose yes or no.' : 'Choose at least one option.'];
  if (!['High', 'Medium', 'Low'].includes(input.severity)) errors.severity = ['Choose High, Medium or Low.'];
  if (Object.keys(errors).length) throw invalidFields(errors);
  const next: StandardRuleRec = {
    id: rec?.id ?? newId(),
    field: field.key,
    operator: input.operator,
    minValue: usesMin ? input.minValue! : null,
    maxValue: usesMax ? input.maxValue! : null,
    values,
    // The category follows from the type.
    side: input.typeId ? (byId(db.contractTypes, input.typeId)?.side ?? 'Buy') : (input.side ?? null),
    typeId: input.typeId ?? null,
    entityId: input.entityId ?? null,
    departmentId: input.departmentId ?? null,
    severity: input.severity,
    reasonRequired: input.reasonRequired ?? input.severity !== 'Low',
    description: input.description?.trim() || null,
    guidance: input.guidance?.trim() || null,
    isActive: input.isActive ?? true,
  };
  if (next.isActive && rules.some((r) => r.id !== next.id && r.isActive && r.field === next.field && r.side === next.side && r.typeId === next.typeId && r.entityId === next.entityId && r.departmentId === next.departmentId))
    throw conflict(`There is already an active rule for ${field.label.toLowerCase()} with the same scope. Change that rule, or give this one a narrower scope.`, 'duplicate');
  if (rec) Object.assign(rec, next);
  else rules.push(next);
  return toStandardRule(db, next);
}
