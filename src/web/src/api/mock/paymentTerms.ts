// Payment terms master data in the mock (December 2026): a starter list like the API's seed,
// maintained by administrators in Settings, by file import or by a sync source.
import type { PaymentTerm, PaymentTermInput } from '../types';
import { newId, type Db } from './db';

export type PaymentTermRec = Omit<PaymentTerm, 'usageCount'> & { updatedAt: string };

const STARTER: [string, string, number][] = [
  ['N14', 'Net 14 days', 14],
  ['N30', 'Net 30 days', 30],
  ['N45', 'Net 45 days', 45],
  ['N60', 'Net 60 days', 60],
  ['N90', 'Net 90 days', 90],
  ['EOM30', '30 days end of month', 30],
  ['PRE', 'Prepayment', 0],
];

/** The list, created on first use (the mock database predates it). */
export function paymentTermsOf(db: Db, now = new Date().toISOString()): PaymentTermRec[] {
  db.paymentTerms ??= STARTER.map(([code, name, days], i) => ({ id: newId(), code, name, days, isActive: true, order: i, source: 'Manual', updatedAt: now }));
  return db.paymentTerms;
}

export const sortTerms = <T extends Pick<PaymentTerm, 'order' | 'days' | 'name'>>(list: T[]): T[] =>
  [...list].sort((a, b) => a.order - b.order || (a.days ?? Infinity) - (b.days ?? Infinity) || a.name.localeCompare(b.name));

/** Field errors for a term, the same checks as the API. */
export function checkTerm(input: Pick<PaymentTermInput, 'code' | 'name' | 'days'>): Record<string, string[]> {
  const errors: Record<string, string[]> = {};
  const name = input.name?.trim() ?? '';
  if (!name || name.length > 100) errors.name = ['Name is required (at most 100 characters).'];
  if (input.code && input.code.trim().length > 40) errors.code = ['Code: at most 40 characters.'];
  if (input.days !== null && input.days !== undefined && (!Number.isInteger(input.days) || input.days < 0 || input.days > 3650)) errors.days = ['Days must be a whole number between 0 and 3650.'];
  return errors;
}
