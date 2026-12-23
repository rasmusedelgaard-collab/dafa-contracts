// New-contract / edit-details form model and validation.
// Required to save (docs/BUILD_BRIEF.md section 4): title, type, counterparty, entity, department,
// owner, reminderRecipient, startDate, endDate-or-openEnded, noticePeriodDays, autoRenew, currency,
// annualValue or totalValue, changeOfControl.
import type { ContractFields, ContractInput, CustomFieldDef, CustomFieldValue, Deviation, FieldRules, ReminderRecipient } from '../api/types';
import { rulesForType, validateCustomFields, validateStandardRules } from './customFields';
import { isIsoDate } from './dates';
import { toDkk } from './format';

/** Form state: text inputs are strings, the two required yes/no answers start unanswered (null). */
export interface ContractDraft {
  title: string;
  counterpartyName: string;
  supplierId: string | null;
  typeId: string;
  entityId: string;
  departmentId: string;
  ownerId: string;
  delegateId: string;
  responsibleId: string;
  reminderRecipient: ReminderRecipient | '';
  startDate: string;
  endDate: string;
  openEnded: boolean;
  noticePeriodDays: string;
  autoRenew: boolean | null;
  renewalMonths: string;
  annualValue: string;
  totalValue: string;
  currency: string;
  paymentTerms: string;
  priceAdjustment: string;
  priceAdjustmentDate: string;
  governingLaw: string;
  liabilityCap: string;
  liabilityCapMonths: string;
  exclusivity: string;
  changeOfControl: boolean | null;
  summary: string;
  /** Release 3: admin-defined fields (by key) and tags. */
  customFields: Record<string, CustomFieldValue>;
  tagIds: string[];
  /** December 2026: why values are outside the DAFA standard, by field. */
  deviationReasons: Record<string, string>;
}

export type DraftField = keyof ContractDraft;
/** Custom-field errors are keyed `customFields.<key>`, as the API returns them. */
export type DraftErrors = Partial<Record<DraftField | `customFields.${string}` | `deviationReasons.${string}`, string>>;

/** Release 3 rules that depend on admin settings. `enforceRequired` is true on create and while a draft. */
export interface DraftRules {
  customFields: CustomFieldDef[];
  fieldRules: FieldRules;
  enforceRequired: boolean;
  /**
   * Edit details on a contract that has no master counterparty (older and imported contracts,
   * CONTRACT_V4 section 3): the API keeps its name, so the form does not demand one. A new
   * contract, and a contract that already has a counterparty, must have one.
   */
  counterpartyOptional?: boolean;
  /**
   * December 2026: fields with a fixed list take only a value from the list. A suggestion from an
   * upload that is not in the list stays visible, marked "not in the list", but cannot be saved.
   * `keep` holds the stored values of an existing contract: an older value stays valid until the
   * field is changed (contracts keep their payment terms text when the list changes).
   */
  choices?: { paymentTerms?: readonly string[]; currencies?: readonly string[]; keep?: { paymentTerms?: string | null; currency?: string | null } };
}

const inList = (list: readonly string[], value: string) => list.some((x) => x.trim().toLowerCase() === value.trim().toLowerCase());

export function emptyDraft(defaults: Partial<ContractDraft> = {}): ContractDraft {
  return {
    title: '',
    counterpartyName: '',
    supplierId: null,
    typeId: '',
    entityId: '',
    departmentId: '',
    ownerId: '',
    delegateId: '',
    responsibleId: '',
    reminderRecipient: 'Owner',
    startDate: '',
    endDate: '',
    openEnded: false,
    noticePeriodDays: '',
    autoRenew: null,
    renewalMonths: '',
    annualValue: '',
    totalValue: '',
    currency: 'DKK',
    paymentTerms: '',
    priceAdjustment: '',
    priceAdjustmentDate: '',
    governingLaw: '',
    liabilityCap: '',
    liabilityCapMonths: '',
    exclusivity: '',
    changeOfControl: null,
    summary: '',
    customFields: {},
    tagIds: [],
    deviationReasons: {},
    ...defaults,
  };
}

/** Parses "1,250,000", "1 250 000" or "1250000.50". Returns null when empty, NaN when invalid. */
export function parseAmount(text: string): number | null {
  const t = text.replace(/[\s,]/g, '');
  if (t === '') return null;
  if (!/^\d+(\.\d+)?$/.test(t)) return Number.NaN;
  return Number(t);
}

/** Parses a non-negative whole number. Returns null when empty, NaN when invalid. */
export function parseWhole(text: string): number | null {
  const t = text.trim();
  if (t === '') return null;
  if (!/^\d+$/.test(t)) return Number.NaN;
  return Number(t);
}

/**
 * Validates the form. `pendingSuggestions` are fields that still hold an AI suggestion the
 * user has neither accepted nor changed; each one blocks saving.
 */
export function validateDraft(d: ContractDraft, pendingSuggestions: Iterable<string> = [], rules?: DraftRules): DraftErrors {
  const e: DraftErrors = {};
  const req = (field: DraftField, message: string) => {
    const v = d[field];
    if (typeof v !== 'string' || v.trim() === '') e[field] = message;
  };

  req('title', 'Enter a title');
  // Release 4: the counterparty must be picked from the master data (no free text).
  if (!d.supplierId && !rules?.counterpartyOptional) e.counterpartyName = d.counterpartyName.trim() ? 'Pick the counterparty from the list' : 'Choose the counterparty';
  req('typeId', 'Choose a document type');
  req('entityId', 'Choose a legal entity');
  req('departmentId', 'Choose a department');
  req('ownerId', 'Choose an owner');
  req('currency', 'Choose a currency');

  if (!d.reminderRecipient) e.reminderRecipient = 'Choose who gets the reminders';
  else if (d.reminderRecipient === 'Delegate' && !d.delegateId) e.delegateId = 'Choose a delegate, or send reminders to someone else';
  else if (d.reminderRecipient === 'Responsible' && !d.responsibleId) e.responsibleId = 'Choose a responsible person, or send reminders to someone else';

  if (!d.startDate) e.startDate = 'Enter the start date';
  else if (!isIsoDate(d.startDate)) e.startDate = 'Enter a valid date';

  if (!d.openEnded) {
    if (!d.endDate) e.endDate = 'Enter the end date, or mark the contract as open-ended';
    else if (!isIsoDate(d.endDate)) e.endDate = 'Enter a valid date';
    else if (isIsoDate(d.startDate) && d.endDate <= d.startDate) e.endDate = 'The end date must be after the start date';
  }

  const notice = parseWhole(d.noticePeriodDays);
  if (notice === null) e.noticePeriodDays = 'Enter the notice period in days (0 if none)';
  else if (Number.isNaN(notice)) e.noticePeriodDays = 'Enter a whole number of days';

  if (d.autoRenew === null) e.autoRenew = 'Choose whether the contract renews automatically';
  else if (d.autoRenew) {
    const months = parseWhole(d.renewalMonths);
    if (months === null || Number.isNaN(months) || months < 1) e.renewalMonths = 'Enter the renewal period in months';
    if (d.openEnded) e.autoRenew = 'An open-ended contract cannot renew automatically';
  }

  const cap = parseWhole(d.liabilityCapMonths ?? '');
  if (cap !== null && (Number.isNaN(cap) || cap > 1200)) e.liabilityCapMonths = 'Enter a whole number of months, up to 1200';

  const annual = parseAmount(d.annualValue);
  const total = parseAmount(d.totalValue);
  if (Number.isNaN(annual)) e.annualValue = 'Enter an amount, for example 1,250,000';
  if (Number.isNaN(total)) e.totalValue = 'Enter an amount, for example 1,250,000';
  if (annual === null && total === null) e.annualValue = 'Enter the annual value or the total value (0 if none)';

  if (d.changeOfControl === null) e.changeOfControl = 'Choose whether there is a change-of-control clause';

  if (d.priceAdjustmentDate && !isIsoDate(d.priceAdjustmentDate)) e.priceAdjustmentDate = 'Enter a valid date';

  const choices = rules?.choices;
  if (choices?.currencies && d.currency.trim() && !inList(choices.currencies, d.currency) && d.currency !== (choices.keep?.currency ?? null)) {
    e.currency = `${d.currency.trim()} is not in the list. Choose a currency from the list`;
  }
  if (choices?.paymentTerms?.length && d.paymentTerms.trim() && !inList(choices.paymentTerms, d.paymentTerms) && d.paymentTerms !== (choices.keep?.paymentTerms ?? null)) {
    e.paymentTerms = 'Not in the list. Choose payment terms from the list';
  }

  for (const field of pendingSuggestions) {
    if (field in d && !e[field as DraftField]) e[field as DraftField] = 'Accept or change the suggestion';
  }

  if (rules && d.typeId) {
    Object.assign(e, validateCustomFields(rules.customFields, d.typeId, d.customFields, rules.enforceRequired, undefined, undefined, d.departmentId));
    if (rules.enforceRequired) {
      const std = validateStandardRules(rulesForType(rules.fieldRules, d.typeId), {
        delegateId: d.delegateId,
        responsibleId: d.responsibleId,
        endDate: d.endDate,
        openEnded: d.openEnded,
        annualValue: d.annualValue,
        totalValue: d.totalValue,
        paymentTerms: d.paymentTerms,
        priceAdjustment: d.priceAdjustment,
        governingLaw: d.governingLaw,
        liabilityCap: d.liabilityCap,
        exclusivity: d.exclusivity,
        summary: d.summary,
      });
      for (const [k, v] of Object.entries(std)) if (!e[k as DraftField]) e[k as DraftField] = v;
    }
  }
  return e;
}

export function hasErrors(errors: DraftErrors): boolean {
  return Object.keys(errors).length > 0;
}

const orNull = (s: string): string | null => (s.trim() === '' ? null : s.trim());

/** Converts a VALID draft to the API body. Call validateDraft first. */
export function draftToInput(d: ContractDraft): ContractInput {
  const autoRenew = d.autoRenew === true;
  return {
    title: d.title.trim(),
    typeId: d.typeId,
    supplierId: d.supplierId,
    counterpartyName: d.counterpartyName.trim(),
    entityId: d.entityId,
    departmentId: d.departmentId,
    ownerId: d.ownerId,
    delegateId: orNull(d.delegateId),
    responsibleId: orNull(d.responsibleId),
    reminderRecipient: d.reminderRecipient || 'Owner',
    startDate: d.startDate,
    endDate: d.openEnded ? null : d.endDate,
    noticePeriodDays: parseWhole(d.noticePeriodDays) ?? 0,
    autoRenew,
    renewalMonths: autoRenew ? parseWhole(d.renewalMonths) : null,
    annualValue: parseAmount(d.annualValue),
    totalValue: parseAmount(d.totalValue),
    currency: d.currency,
    paymentTerms: orNull(d.paymentTerms),
    priceAdjustment: orNull(d.priceAdjustment),
    priceAdjustmentDate: orNull(d.priceAdjustmentDate),
    governingLaw: orNull(d.governingLaw),
    liabilityCap: orNull(d.liabilityCap),
    liabilityCapMonths: parseWhole(d.liabilityCapMonths ?? ''),
    exclusivity: orNull(d.exclusivity),
    changeOfControl: d.changeOfControl === true,
    summary: orNull(d.summary),
    customFields: Object.fromEntries(Object.entries(d.customFields).filter(([, v]) => !(v === null || v === '' || (Array.isArray(v) && v.length === 0)))),
    tagIds: d.tagIds,
    ...(Object.keys(d.deviationReasons ?? {}).length > 0 ? { deviationReasons: d.deviationReasons } : {}),
  };
}

const str = (n: number | null): string => (n === null ? '' : String(n));

/** Loads an existing contract into the form (edit details). */
export function fieldsToDraft(c: Omit<ContractFields, 'changeOfControl'> & { changeOfControl: boolean | null; customFields?: Record<string, CustomFieldValue>; tags?: { id: string }[]; deviations?: Deviation[] }): ContractDraft {
  return {
    title: c.title,
    counterpartyName: c.counterpartyName,
    supplierId: c.supplierId,
    typeId: c.typeId,
    entityId: c.entityId,
    departmentId: c.departmentId,
    ownerId: c.ownerId,
    delegateId: c.delegateId ?? '',
    responsibleId: c.responsibleId ?? '',
    reminderRecipient: c.reminderRecipient,
    startDate: c.startDate,
    endDate: c.endDate ?? '',
    openEnded: c.endDate === null,
    noticePeriodDays: str(c.noticePeriodDays),
    autoRenew: c.autoRenew,
    renewalMonths: str(c.renewalMonths),
    annualValue: str(c.annualValue),
    totalValue: str(c.totalValue),
    currency: c.currency,
    paymentTerms: c.paymentTerms ?? '',
    priceAdjustment: c.priceAdjustment ?? '',
    priceAdjustmentDate: c.priceAdjustmentDate ?? '',
    governingLaw: c.governingLaw ?? '',
    liabilityCap: c.liabilityCap ?? '',
    liabilityCapMonths: str(c.liabilityCapMonths ?? null),
    exclusivity: c.exclusivity ?? '',
    changeOfControl: c.changeOfControl,
    summary: c.summary ?? '',
    customFields: { ...(c.customFields ?? {}) },
    tagIds: (c.tags ?? []).map((t) => t.id),
    deviationReasons: Object.fromEntries((c.deviations ?? []).filter((x) => x.field && x.reason).map((x) => [x.field!, x.reason!])),
  };
}

/**
 * Server-side style validation of an API body, used by the mock so it rejects what the real
 * API would. Returns RFC 7807 `errors` (field -> messages).
 */
export function validateInput(i: Partial<ContractInput>): Record<string, string[]> {
  const errors: Record<string, string[]> = {};
  const add = (field: string, message: string) => {
    (errors[field] ??= []).push(message);
  };
  const text = (field: keyof ContractInput) => {
    const v = i[field];
    if (typeof v !== 'string' || v.trim() === '') add(field, 'Required');
  };
  (['title', 'typeId', 'counterpartyName', 'entityId', 'departmentId', 'ownerId', 'reminderRecipient', 'currency'] as const).forEach(text);
  if (!isIsoDate(i.startDate)) add('startDate', 'A valid start date is required');
  if (i.endDate !== null && i.endDate !== undefined) {
    if (!isIsoDate(i.endDate)) add('endDate', 'Not a valid date');
    else if (isIsoDate(i.startDate) && i.endDate <= i.startDate) add('endDate', 'Must be after the start date');
  }
  if (typeof i.noticePeriodDays !== 'number' || i.noticePeriodDays < 0 || !Number.isInteger(i.noticePeriodDays)) add('noticePeriodDays', 'Required, in whole days');
  if (typeof i.autoRenew !== 'boolean') add('autoRenew', 'Required');
  else if (i.autoRenew && !(typeof i.renewalMonths === 'number' && i.renewalMonths >= 1)) add('renewalMonths', 'Required when the contract renews automatically');
  if (typeof i.changeOfControl !== 'boolean') add('changeOfControl', 'Required');
  const hasValue = (v: unknown) => typeof v === 'number' && Number.isFinite(v) && v >= 0;
  if (!hasValue(i.annualValue) && !hasValue(i.totalValue)) add('annualValue', 'Annual value or total value is required');
  if (i.reminderRecipient === 'Delegate' && !i.delegateId) add('delegateId', 'Required when reminders go to the delegate');
  if (i.reminderRecipient === 'Responsible' && !i.responsibleId) add('responsibleId', 'Required when reminders go to the responsible person');
  return errors;
}

/** Contract value in DKK for the approval route: the larger of total and annual value, as the API uses. */
export function routeValue(d: Pick<ContractDraft, 'totalValue' | 'annualValue' | 'currency'>): number {
  const amount = (text: string) => {
    const n = parseAmount(text);
    return n !== null && !Number.isNaN(n) ? n : 0;
  };
  return Math.round(toDkk(Math.max(amount(d.totalValue), amount(d.annualValue)), d.currency));
}
