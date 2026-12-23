import { describe, expect, it } from 'vitest';
import type { ContractInput, StandardRuleInput } from '../types';
import { createMockApi } from './mockApi';
import { monthsBetween } from './standard';
import { departmentId, ENT, entityId, DEP, TYP, typeId, USER } from './seed';

const TODAY = '2026-12-07';
const as = (userId: string) => createMockApi({ today: TODAY, userId });
const rule = (over: Partial<StandardRuleInput>): StandardRuleInput => ({ field: 'paymentTerms', operator: 'AtLeast', minValue: 60, maxValue: null, values: [], side: 'Buy', typeId: null, entityId: null, departmentId: null, severity: 'High', reasonRequired: true, description: null, guidance: null, isActive: true, ...over });

function contract(api: ReturnType<typeof as>, over: Partial<ContractInput> = {}): ContractInput {
  return {
    title: 'Gaskets', typeId: typeId(TYP.direct), supplierId: api.db.suppliers[0]!.id, counterpartyName: 'x', entityId: entityId(ENT.dafa), departmentId: departmentId(DEP.purchasing), ownerId: USER.jon, delegateId: null, responsibleId: null,
    reminderRecipient: 'Owner', startDate: '2027-01-01', endDate: '2028-12-31', noticePeriodDays: 90, autoRenew: false, renewalMonths: null, annualValue: 400_000, totalValue: null, currency: 'DKK', paymentTerms: 'Net 30 days',
    priceAdjustment: null, priceAdjustmentDate: null, governingLaw: 'Danish law', liabilityCap: null, exclusivity: null, changeOfControl: false, summary: null, ...over,
  };
}

describe('DAFA standard', () => {
  it('flags supplier payment terms below 60 days, and customer terms above 30', async () => {
    const api = as(USER.jon);
    const result = async (type: string, paymentTerms: string | null) => (await api.checkStandard({ typeId: type, paymentTerms })).find((d) => d.field === 'paymentTerms')?.result;
    const sell = api.db.contractTypes.find((t) => t.side === 'Sell')!.id;
    expect(await result(typeId(TYP.direct), 'Net 45 days')).toBe('Outside');
    expect(await result(typeId(TYP.direct), 'Net 60 days')).toBe('Within');
    expect(await result(typeId(TYP.direct), 'As agreed')).toBe('Check');
    expect(await result(typeId(TYP.direct), null)).toBe('NotStated');
    expect(await result(sell, 'Net 45 days')).toBe('Outside');
    expect(await result(sell, 'Net 30 days')).toBe('Within');
    expect(await api.checkStandard({ paymentTerms: 'Net 30 days' })).toEqual([]);
  });

  it('lets the most specific rule count, with the legal entity first on a tie', async () => {
    const api = as(USER.pet);
    await api.admin.createStandardRule(rule({ typeId: typeId(TYP.direct), minValue: 45 }));
    await api.admin.createStandardRule(rule({ operator: 'AtMost', minValue: null, maxValue: 30, entityId: entityId(ENT.sverige) }));
    const standard = async (entity: string) => (await api.checkStandard({ typeId: typeId(TYP.direct), entityId: entity, paymentTerms: 'Net 30 days' })).find((d) => d.field === 'paymentTerms')?.standard;
    expect(await standard(entityId(ENT.dafa))).toBe('At least 45 days');
    expect(await standard(entityId(ENT.sverige))).toBe('At most 30 days');
  });

  it('needs a reason to submit, and keeps the result when the rule changes', async () => {
    const api = as(USER.jon);
    const draft = await api.createContract(contract(api));
    await expect(api.submitContract(draft.id)).rejects.toMatchObject({ status: 400, problem: { errors: { 'deviationReasons.paymentTerms': [expect.stringContaining('At least 60 days')] } } });
    const sent = await api.submitContract(draft.id, { deviationReasons: { paymentTerms: 'Sole supplier' } });
    expect(sent.status).toBe('InApproval');
    for (const r of api.db.standardRules!) r.minValue = 90;
    expect((await api.getContract(draft.id)).deviations[0]).toMatchObject({ standard: 'At least 60 days', reason: 'Sole supplier', severity: 'High' });
  });

  it('drops a reason when the value it was given for changes', async () => {
    const api = as(USER.jon);
    const draft = await api.createContract(contract(api, { deviationReasons: { paymentTerms: 'Sole supplier' } }));
    expect(draft.deviations[0]?.reason).toBe('Sole supplier');
    const changed = await api.updateContract(draft.id, contract(api, { paymentTerms: 'Net 14 days' }));
    expect(changed.deviations[0]).toMatchObject({ field: 'paymentTerms', value: 'Net 14 days' });
    expect(changed.deviations[0]?.reason).toBeFalsy();
  });

  it('refuses a second active rule with the same scope, and is for administrators only', async () => {
    const api = as(USER.pet);
    await expect(api.admin.createStandardRule(rule({ minValue: 90 }))).rejects.toMatchObject({ status: 409 });
    await expect(api.admin.createStandardRule(rule({ minValue: null, isActive: false }))).rejects.toMatchObject({ status: 400 });
    await expect(as(USER.jon).admin.getStandardRules()).rejects.toMatchObject({ status: 403 });
  });

  it('counts months with the last day included', () => {
    expect(monthsBetween('2026-01-01', '2026-12-31')).toBe(12);
    expect(monthsBetween('2026-01-15', '2027-07-14')).toBe(18);
    expect(monthsBetween('2024-02-29', '2025-02-27')).toBe(12);
    expect(monthsBetween('2026-01-01', '2026-01-15')).toBe(0.5);
  });
});
