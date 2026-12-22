import { describe, expect, it } from 'vitest';
import type { Lookups } from '../api/types';
import { applySuggestions, matchPaymentTerm } from './suggestions';
import { emptyDraft, validateDraft } from './validation';

const lookups: Lookups = {
  entities: [{ id: 'e1', name: 'DAFA A/S' }],
  departments: [{ id: 'd1', name: 'Purchasing' }],
  contractTypes: [{ id: 't1', name: 'Logistics' }],
  users: [{ id: 'u1', name: 'Mette Kjær', initials: 'MK', departmentIds: ['d1'] }],
  currencies: ['DKK'],
};

describe('applying AI suggestions to the form', () => {
  it('fills text, lookup (by id or by name) and yes/no fields and reports them as pending', () => {
    const { draft, fields } = applySuggestions(
      emptyDraft({ openEnded: true }),
      [
        { field: 'counterpartyName', value: 'ScanFreight', confidence: 0.9 },
        { field: 'typeId', value: 't1', confidence: 0.8 },
        { field: 'entityId', value: 'dafa a/s', confidence: 0.8 },
        { field: 'endDate', value: '2028-12-31', confidence: 0.8 },
        { field: 'autoRenew', value: 'true', confidence: 0.7 },
        { field: 'changeOfControl', value: 'No', confidence: 0.7 },
      ],
      lookups,
    );
    expect(draft).toMatchObject({ counterpartyName: 'ScanFreight', typeId: 't1', entityId: 'e1', endDate: '2028-12-31', openEnded: false, autoRenew: true, changeOfControl: false });
    expect(fields).toEqual(['counterpartyName', 'typeId', 'entityId', 'endDate', 'autoRenew', 'changeOfControl']);
  });

  it('drops unknown fields, unknown lookup values and empty values', () => {
    const before = emptyDraft({ title: 'Keep me' });
    const { draft, fields } = applySuggestions(
      before,
      [
        { field: 'somethingElse', value: 'x', confidence: 1 },
        { field: 'departmentId', value: 'Legal', confidence: 1 },
        { field: 'title', value: '  ', confidence: 1 },
        { field: 'autoRenew', value: 'maybe', confidence: 1 },
      ],
      lookups,
    );
    expect(fields).toEqual([]);
    expect(draft).toEqual(before);
  });
});

describe('fixed-choice fields (December 2026)', () => {
  const term = (name: string, days: number | null, code: string | null = null) => ({ id: name, code, name, days, isActive: true, order: 0, source: 'Manual', usageCount: 0 });
  const withTerms: Lookups = { ...lookups, currencies: ['DKK', 'EUR'], paymentTerms: [term('Net 30 days', 30, 'N30'), term('Net 60 days', 60), term('Current month + 30 days', 30)] };

  it('matches a suggested payment term to the list by name, code or plain net days', () => {
    expect(matchPaymentTerm('net 30 DAYS', withTerms)).toBe('Net 30 days');
    expect(matchPaymentTerm('N30', withTerms)).toBe('Net 30 days');
    expect(matchPaymentTerm('60 days net', withTerms)).toBe('Net 60 days');
    expect(matchPaymentTerm('Netto 45 dage', withTerms)).toBe('Netto 45 dage');
  });

  it('keeps a suggestion that is not in the list, and the form refuses it until a listed value is chosen', () => {
    const { draft } = applySuggestions(
      emptyDraft(),
      [
        { field: 'paymentTerms', value: 'Netto 45 dage', confidence: 0.5 },
        { field: 'currency', value: 'pln', confidence: 0.5 },
      ],
      withTerms,
    );
    expect(draft.paymentTerms).toBe('Netto 45 dage');
    expect(draft.currency).toBe('PLN');
    const rules = { customFields: [], fieldRules: { types: {} } as never, enforceRequired: false, choices: { paymentTerms: withTerms.paymentTerms!.map((t) => t.name), currencies: withTerms.currencies } };
    const errors = validateDraft(draft, [], rules);
    expect(errors.paymentTerms).toBe('Not in the list. Choose payment terms from the list');
    expect(errors.currency).toBe('PLN is not in the list. Choose a currency from the list');
    expect(validateDraft({ ...draft, paymentTerms: 'Net 60 days', currency: 'EUR' }, [], rules).paymentTerms).toBeUndefined();
  });

  it('lets an existing contract keep a stored value that is no longer in the list until it is changed', () => {
    const draft = { ...emptyDraft(), paymentTerms: 'Old 14 days', currency: 'SEK' };
    const rules = { customFields: [], fieldRules: { types: {} } as never, enforceRequired: false, choices: { paymentTerms: ['Net 30 days'], currencies: ['DKK'], keep: { paymentTerms: 'Old 14 days', currency: 'SEK' } } };
    const errors = validateDraft(draft, [], rules);
    expect(errors.paymentTerms).toBeUndefined();
    expect(errors.currency).toBeUndefined();
    expect(validateDraft({ ...draft, paymentTerms: 'Other' }, [], rules).paymentTerms).toBeDefined();
  });
});
