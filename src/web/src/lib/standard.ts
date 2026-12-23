// The DAFA standard (December 2026): which fields a rule can cover, how a limit is written, and
// the values of a form that are sent to be checked. The API owns the rules and the comparison.
import type { ContractInput, ContractSide, CustomFieldDef, Deviation, Id, NamedRef, StandardOperator, StandardRule, StandardRuleInput } from '../api/types';
import { isIsoDate } from './dates';
import { SIDE_LABEL } from './sides';
import { parseWhole, type ContractDraft, type DraftField } from './validation';

export type StandardFieldKind = 'Number' | 'Text' | 'YesNo' | 'Choice';

export interface StandardField {
  key: string;
  label: string;
  kind: StandardFieldKind;
  unit: string;
  /** Options of a choice field. */
  options?: string[];
}

/** Custom fields are "cf." + their key. */
export const CUSTOM_PREFIX = 'cf.';

export const STANDARD_FIELDS: readonly StandardField[] = [
  { key: 'paymentTerms', label: 'Payment terms', kind: 'Number', unit: 'days' },
  { key: 'noticePeriodDays', label: 'Notice period', kind: 'Number', unit: 'days' },
  { key: 'renewalMonths', label: 'Renewal period', kind: 'Number', unit: 'months' },
  { key: 'contractMonths', label: 'Contract length', kind: 'Number', unit: 'months' },
  { key: 'liabilityCapMonths', label: 'Liability cap', kind: 'Number', unit: 'months of fees' },
  { key: 'governingLaw', label: 'Governing law', kind: 'Text', unit: '' },
  { key: 'priceAdjustment', label: 'Price adjustment', kind: 'Text', unit: '' },
  { key: 'changeOfControl', label: 'Change-of-control clause', kind: 'YesNo', unit: '' },
];

const CUSTOM_KINDS: Partial<Record<CustomFieldDef['type'], StandardFieldKind>> = { Number: 'Number', Choice: 'Choice', YesNo: 'YesNo' };

/** Built-in fields plus the custom fields whose type can be compared with a limit. */
export function standardFields(customFields: readonly CustomFieldDef[]): StandardField[] {
  const custom = customFields.flatMap((d) => {
    const kind = CUSTOM_KINDS[d.type];
    return kind ? [{ key: CUSTOM_PREFIX + d.key, label: d.label, kind, unit: '', options: d.options }] : [];
  });
  return [...STANDARD_FIELDS, ...custom];
}

const OPERATORS: Record<StandardFieldKind, StandardOperator[]> = {
  Number: ['AtLeast', 'AtMost', 'Between', 'Stated'],
  Text: ['Contains', 'Stated'],
  YesNo: ['YesNo', 'Stated'],
  Choice: ['OneOf', 'Stated'],
};
export const operatorsOf = (kind: StandardFieldKind): StandardOperator[] => OPERATORS[kind];

export const OPERATOR_LABEL: Record<StandardOperator, string> = {
  AtLeast: 'At least',
  AtMost: 'At most',
  Between: 'Between',
  OneOf: 'One of',
  Contains: 'Mentions one of these words',
  YesNo: 'Must be',
  Stated: 'Must be filled in',
};

/** The standard in words: the administrator's description, or one written from the limit (same as the API). */
export function describeStandard(rule: Pick<StandardRuleInput, 'operator' | 'minValue' | 'maxValue' | 'values' | 'description'>, field: Pick<StandardField, 'unit'>): string {
  if (rule.description?.trim()) return rule.description.trim();
  const unit = field.unit ? ` ${field.unit}` : '';
  const values = rule.values ?? [];
  switch (rule.operator) {
    case 'AtLeast':
      return `At least ${rule.minValue ?? 0}${unit}`;
    case 'AtMost':
      return `At most ${rule.maxValue ?? 0}${unit}`;
    case 'Between':
      return `Between ${rule.minValue ?? 0} and ${rule.maxValue ?? 0}${unit}`;
    case 'OneOf':
      return `${values.length === 1 ? '' : 'One of: '}${values.join(', ')}`;
    case 'Contains':
      return `Mentions ${values.join(' or ')}`;
    case 'YesNo':
      return values.includes('yes') ? 'Yes' : 'No';
    case 'Stated':
      return 'Must be stated';
  }
}

/** Where a rule applies, in words: "Supplier documents, DAFA Sverige AB". */
export function describeStandardScope(rule: Pick<StandardRule, 'side' | 'typeId' | 'entityId' | 'departmentId'>, names: { contractTypes: NamedRef[]; entities: NamedRef[]; departments: NamedRef[] }): string {
  const name = (list: NamedRef[], id: Id | null) => (id ? (list.find((x) => x.id === id)?.name ?? 'Unknown') : null);
  const type = name(names.contractTypes, rule.typeId);
  const parts = [type ?? (rule.side ? `${SIDE_LABEL[rule.side as ContractSide]} documents` : null), name(names.entities, rule.entityId), name(names.departments, rule.departmentId)].filter(Boolean);
  return parts.length ? parts.join(', ') : 'All documents';
}

/** The form field a checked field belongs to, for the mark beside it. */
export function formFieldOf(field: string): DraftField | null {
  if (field === 'contractMonths') return 'endDate';
  return field.startsWith(CUSTOM_PREFIX) ? null : (field as DraftField);
}

export const isOutside = (d: Deviation): boolean => d.result === 'Outside';
/** Deviations that stop a submission until someone writes why. */
export function missingReasons(items: readonly Deviation[], reasons: Readonly<Record<string, string>>): Deviation[] {
  return items.filter((d) => isOutside(d) && d.reasonRequired && !!d.field && !(reasons[d.field] ?? '').trim());
}

export const reasonKey = (field: string) => `deviationReasons.${field}` as const;
export const REASON_MISSING = 'Give a reason for the approver';

/**
 * What the check needs from a form that is still being filled in. Values that are not valid yet are
 * left out: the form shows its own error for them.
 */
export function draftToCheck(d: ContractDraft): Partial<ContractInput> & { openEnded: boolean } {
  const whole = (text: string | undefined) => {
    const n = parseWhole(text ?? '');
    return n === null || Number.isNaN(n) ? null : n;
  };
  const text = (value: string | undefined) => value?.trim() || null;
  const date = (value: string) => (isIsoDate(value) ? value : undefined);
  return {
    typeId: d.typeId || undefined,
    entityId: d.entityId || undefined,
    departmentId: d.departmentId || undefined,
    startDate: date(d.startDate),
    endDate: d.openEnded ? null : (date(d.endDate) ?? null),
    openEnded: d.openEnded,
    noticePeriodDays: whole(d.noticePeriodDays),
    autoRenew: d.autoRenew === true,
    renewalMonths: whole(d.renewalMonths),
    paymentTerms: text(d.paymentTerms),
    priceAdjustment: text(d.priceAdjustment),
    governingLaw: text(d.governingLaw),
    liabilityCap: text(d.liabilityCap),
    liabilityCapMonths: whole(d.liabilityCapMonths),
    changeOfControl: d.changeOfControl ?? undefined,
    customFields: d.customFields,
  };
}
