import type { Lookups, Suggestion } from '../api/types';
import type { ContractDraft, DraftField } from './validation';

/** Draft fields an AI suggestion may fill, and how the value is read. */
const FIELD_KIND: Partial<Record<DraftField, 'text' | 'bool' | 'type' | 'entity' | 'department' | 'user'>> = {
  title: 'text',
  counterpartyName: 'text',
  typeId: 'type',
  entityId: 'entity',
  departmentId: 'department',
  ownerId: 'user',
  delegateId: 'user',
  responsibleId: 'user',
  startDate: 'text',
  endDate: 'text',
  noticePeriodDays: 'text',
  autoRenew: 'bool',
  renewalMonths: 'text',
  annualValue: 'text',
  totalValue: 'text',
  currency: 'text',
  paymentTerms: 'text',
  priceAdjustment: 'text',
  priceAdjustmentDate: 'text',
  governingLaw: 'text',
  liabilityCap: 'text',
  liabilityCapMonths: 'text',
  exclusivity: 'text',
  changeOfControl: 'bool',
  summary: 'text',
};

function resolveRef(list: { id: string; name: string }[], value: string): string | null {
  const v = value.trim().toLowerCase();
  return list.find((x) => x.id.toLowerCase() === v)?.id ?? list.find((x) => x.name.toLowerCase() === v)?.id ?? null;
}

/**
 * December 2026: a suggested payment term is matched to the list (name, then code, then "Net N days"
 * to the one active term of N days). Without a match the suggested text is kept: the form marks it
 * "not in the list" and it cannot be saved until a term from the list is chosen.
 */
export function matchPaymentTerm(value: string, lookups: Lookups): string {
  const terms = lookups.paymentTerms ?? [];
  const v = value.trim().toLowerCase();
  const byName = terms.find((t) => t.name.trim().toLowerCase() === v);
  if (byName) return byName.name;
  const byCode = terms.find((t) => t.code && t.code.trim().toLowerCase() === v);
  if (byCode) return byCode.name;
  // "Net 30 days", "30 days net", "netto 30 dage": the one plain net term with that number of days.
  const net = /\bnet(?:to)?\b/i.test(value) && !/month|måned|monat|månad|miesiąc|mese/i.test(value) ? /(\d{1,3})/.exec(value) : null;
  if (net) {
    const days = Number(net[1]);
    const same = terms.filter((t) => t.days === days && !/month|måned|monat|månad|miesiąc|mese/i.test(t.name));
    if (same.length === 1) return same[0]!.name;
  }
  return value;
}

export interface AppliedSuggestions {
  draft: ContractDraft;
  /** Fields that now hold a suggestion waiting for the user to accept or change it. */
  fields: DraftField[];
}

/**
 * Writes the analyzer's suggestions into the form. Id fields accept either the lookup id or its
 * name; suggestions for unknown fields or unknown lookup values are dropped.
 */
export function applySuggestions(draft: ContractDraft, suggestions: Suggestion[], lookups: Lookups): AppliedSuggestions {
  const next: ContractDraft = { ...draft };
  const fields: DraftField[] = [];
  const set = <K extends DraftField>(field: K, value: ContractDraft[K]) => {
    next[field] = value;
    fields.push(field);
  };

  for (const s of suggestions) {
    const field = s.field as DraftField;
    const kind = FIELD_KIND[field];
    if (!kind || s.value === null || s.value === undefined || String(s.value).trim() === '') continue;
    const value = String(s.value).trim();
    if (kind === 'bool') {
      const lower = value.toLowerCase();
      if (['true', 'yes'].includes(lower)) set(field as 'autoRenew' | 'changeOfControl', true);
      else if (['false', 'no'].includes(lower)) set(field as 'autoRenew' | 'changeOfControl', false);
    } else if (field === 'paymentTerms') {
      set('paymentTerms', matchPaymentTerm(value, lookups));
    } else if (field === 'currency') {
      set('currency', lookups.currencies.find((c) => c.toUpperCase() === value.toUpperCase()) ?? value.toUpperCase());
    } else if (kind === 'text') {
      set(field as 'title', value);
    } else {
      const list = kind === 'type' ? lookups.contractTypes : kind === 'entity' ? lookups.entities : kind === 'department' ? lookups.departments : lookups.users;
      const id = resolveRef(list, value);
      if (id) set(field as 'typeId', id);
    }
  }
  if (fields.includes('endDate')) next.openEnded = false;
  return { draft: next, fields: [...new Set(fields)] };
}

/** December 2026: per field, what the reader asks the user to check (a date that can be read two ways). */
export function suggestionNotes(suggestions: readonly Suggestion[] | undefined): Record<string, string> {
  const notes: Record<string, string> = {};
  for (const s of suggestions ?? []) if (s.note) notes[s.field] = s.note;
  return notes;
}

/** "Accept all" leaves the fields with a note: the user checks those one by one. */
export function acceptAllLabel(pending: number, acceptable: number): string {
  if (pending === 0) return 'All suggestions handled';
  if (acceptable === 0) return 'Check the marked fields';
  return 'Accept all suggestions';
}
