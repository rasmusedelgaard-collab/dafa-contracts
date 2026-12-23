import { describe, expect, it } from 'vitest';
import type { DataControlCheck, DataControlItem } from '../api/types';
import { applyFilter, bucketOf, gaugeOf, groupGaps, levelOf, sentence } from './dataControl';

const check = (c: Partial<DataControlCheck>): DataControlCheck => ({ field: 'paymentTerms', result: 'Outside', severity: 'High', value: 'Net 45 days', standard: 'At least 60 days', reason: null, number: 45, min: 60, max: null, atSubmission: null, ...c });
const item = (id: string, entity: string, checks: DataControlCheck[], more: Partial<DataControlItem> = {}): DataControlItem => ({
  id, contractNo: `C-${id}`, title: `Document ${id}`, counterparty: 'Acme', typeId: 't', typeName: 'Type', side: 'Buy', entityId: entity, entityName: `Entity ${entity}`, departmentId: 'd', departmentName: 'Dept', ownerId: 'o', ownerName: 'Owner', status: 'Active', missingData: [], checks, followUp: null, ...more,
});
const gap = check({ field: 'governingLaw', result: 'NotStated', value: '', number: null, min: null });
const days = { unit: 'days' };

describe('Data control', () => {
  it('says what is wrong in plain words', () => {
    expect(sentence(check({}), days)).toBe('15 days shorter than the standard');
    expect(sentence(check({ value: 'Net 31 days', number: 31, min: null, max: 30 }), days)).toBe('1 day longer than the standard');
    expect(sentence(check({ field: 'liabilityCapMonths', number: 6, min: 12 }), { unit: 'months of fees' })).toBe('6 months below the standard');
    expect(sentence(check({ field: 'cf.score', number: 2.5, min: 4 }), { unit: '' })).toBe('1.5 below the standard');
    expect(sentence(check({ number: null, value: 'Open-ended' }), days)).toBe('differs from the standard');
    expect(sentence(check({ result: 'Check', number: null, value: 'As agreed' }), days)).toBe('cannot be compared with the standard');
    expect(sentence(gap, undefined)).toBe('not stated');
  });

  it('places the value and the allowed range on one scale', () => {
    expect(gaugeOf(check({ number: 30 }))).toEqual({ value: 38.5, from: 76.9, to: 100, at: 76.9, limit: '60' });
    expect(gaugeOf(check({ number: 100, min: 30, max: 60 }))).toMatchObject({ from: 23.1, to: 46.2, limit: '30–60' });
    expect(gaugeOf(gap)).toBeNull();
    expect(gaugeOf(check({ number: 0, min: 0 }))).toBeNull();
  });

  it('gives a document its most serious level, and none without a rule', () => {
    expect(bucketOf(check({ severity: 'Low' }))).toBe('medium');
    expect(levelOf(item('1', 'a', [gap, check({ severity: 'Medium' })]))).toBe('medium');
    expect(levelOf(item('1', 'a', []))).toBe('none');
  });

  it('filters on every choice together, and can leave one out', () => {
    const items = [item('1', 'a', [check({}), gap]), item('2', 'b', [check({})]), item('3', 'b', [gap], { missingData: ['Owner'] })];
    const ids = (list: DataControlItem[]) => list.map((i) => i.id).join();
    const filter = { term: { field: 'governingLaw', bucket: 'gap' as const }, entity: 'b' };
    expect(ids(applyFilter(items, filter))).toBe('3');
    expect(ids(applyFilter(items, filter, ['entity']))).toBe('1,3');
    expect(ids(applyFilter(items, { missing: true }))).toBe('3');
    expect(ids(applyFilter(items, { q: 'acme c-2' }))).toBe('2');
    expect(ids(applyFilter(items, {}))).toBe('1,2,3');
  });

  it('ranks who can fix it, for one term when one is chosen', () => {
    const items = [item('1', 'a', [check({}), gap]), item('2', 'b', [check({})]), item('3', 'c', [check({ result: 'Within', severity: 'None' })])];
    expect(groupGaps(items, 'entity').map((g) => [g.id, g.terms, g.documents])).toEqual([['a', 2, 1], ['b', 1, 1]]);
    expect(groupGaps(items, 'entity', { field: 'governingLaw', bucket: 'gap' }).map((g) => g.id)).toEqual(['a']);
  });
});
