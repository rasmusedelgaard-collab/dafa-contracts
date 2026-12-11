// December 2026, customer contracts: sides on the contract types, the seeded sell-side types, customers
// with ERP customer numbers (one supplier is also a customer) and a few customer contracts owned by Sales.
// Mirrors SeedCustomerDemoAsync in the API's DatabaseInitializer. Applied last, so earlier seeds keep
// their ids and order.
import type { ApprovalRule, ContractSide } from '../types';
import { addDays } from '../../lib/dates';
import { seedId, type Db } from './db';

const G = { type: 40, customer: 41, contract: 42, document: 43, rule: 44 };

/** Seeded sell-side contract types, in order (same names as the API seed). */
export const SELL_SIDE_TYPES = [
  'Customer – framework and supply agreement',
  'Customer – sales terms',
  'Customer – price and tender agreement',
  'Customer – rebate and bonus agreement',
  'Distributor and agent agreement',
  'Customer – quality and SLA agreement',
  'Customer – consignment and VMI',
];

const NEUTRAL_TYPES = ['NDA', 'R&D and partnership', 'Corporate (shareholder, M&A)', 'Other'];

export const sellTypeId = (i: number) => seedId(G.type, i + 1);
export const customerId = (i: number) => seedId(G.customer, i + 1);

/** [name, country, ERP customer no.] */
export const CUSTOMERS: [string, string, string][] = [
  ['Skandinavisk Dør & Vindue A/S', 'DK', '10040'],
  ['Bauprofi Fenster GmbH', 'DE', '20110'],
  ['Nordic Caravan Components AB', 'SE', '30220'],
  ['Hjem & Have Byggemarked A/S', 'DK', '10560'],
];

export function extendCustomers(db: Db, today: string): Db {
  for (const t of db.contractTypes) {
    t.side = (NEUTRAL_TYPES.includes(t.name) ? 'Neutral' : 'Buy') as ContractSide;
  }
  const other = db.contractTypes.findIndex((t) => t.name === 'Other');
  const sellTypes = SELL_SIDE_TYPES.map((name, i) => ({ id: sellTypeId(i), name, isActive: true, side: 'Sell' as ContractSide }));
  // Keep "Other" last.
  db.contractTypes.splice(other < 0 ? db.contractTypes.length : other, 0, ...sellTypes);

  CUSTOMERS.forEach(([name, country, no], i) => {
    db.suppliers.push({
      id: customerId(i),
      name,
      country,
      vatNo: `${country}38${String(104_040 + i * 517).padStart(6, '0')}`,
      kind: 'Customer',
      externalId: null,
      erpCustomerNo: no,
      city: null,
      email: null,
      phone: null,
      isActive: true,
      source: 'Seed',
      updatedAt: `${addDays(today, -60 + i)}T08:00:00Z`,
    });
  });

  // A supplier that is also a customer: one record, both ERP numbers.
  const both = db.suppliers.find((s) => s.name === 'Great Lakes Warehousing LLC');
  if (both) {
    both.kind = 'CustomerAndSupplier';
    both.erpCustomerNo = '40310';
  }

  const template = db.contracts.find((c) => c.status === 'Active' && c.autoRenew) ?? db.contracts[0];
  const kar = db.users.find((u) => u.email.startsWith('karen'))?.id ?? template?.ownerId ?? '';
  const sales = db.departments.find((d) => d.name === 'Sales')?.id ?? template?.departmentId ?? '';
  const entity = (name: string) => db.entities.find((e) => e.name === name)?.id ?? template?.entityId ?? '';
  const specs: { t: string; cp: string; type: number; en: string; av: number; cur: string; end: number; np: number; coc?: boolean; excl?: string }[] = [
    { t: 'Framework supply agreement – window and door seals', cp: customerId(0), type: 0, en: 'DAFA A/S', av: 8_500_000, cur: 'DKK', end: 300, np: 180, coc: true },
    { t: 'Price agreement 2026 – sealing profiles', cp: customerId(1), type: 2, en: 'DAFA Deutschland GmbH', av: 2_100_000, cur: 'EUR', end: 40, np: 30 },
    { t: 'Volume rebate agreement – caravan components', cp: customerId(2), type: 3, en: 'DAFA Sverige AB', av: 3_200_000, cur: 'SEK', end: 190, np: 60 },
    { t: 'Distribution agreement – North America', cp: both?.id ?? customerId(3), type: 4, en: 'DAFA US Inc.', av: 1_200_000, cur: 'USD', end: 420, np: 120, excl: 'Exclusive distributor for the US and Canada' },
  ];
  if (!template) return db;
  specs.forEach((s, i) => {
    const id = seedId(G.contract, i + 1);
    const cp = db.suppliers.find((x) => x.id === s.cp);
    db.contracts.push({
      ...structuredClone(template),
      id,
      contractNo: `C-2026-${String(900 + i).padStart(4, '0')}`,
      title: s.t,
      typeId: sellTypeId(s.type),
      supplierId: s.cp,
      counterpartyName: cp?.name ?? '',
      entityId: entity(s.en),
      departmentId: sales,
      ownerId: kar,
      delegateId: null,
      responsibleId: null,
      reminderRecipient: 'Owner',
      endDate: addDays(today, s.end),
      noticePeriodDays: s.np,
      annualValue: s.av,
      totalValue: null,
      currency: s.cur,
      changeOfControl: s.coc ?? false,
      exclusivity: s.excl ?? null,
      summary: null,
      status: 'Active',
      renewalDecision: null,
      renewalDecidedBy: null,
      renewalDecidedAt: null,
      renewalComment: null,
      createdBy: kar,
      deviations: [],
      tagIds: [],
      customFields: {},
    });
    db.documents.push({
      id: seedId(G.document, i + 1),
      contractId: id,
      name: `${s.t}.pdf`,
      kind: 'Main',
      storeKey: `seed/customers/${i + 1}`,
      version: 1,
      size: 240_000 + i * 7_000,
      uploadedBy: kar,
      uploadedAt: `${addDays(today, -200)}T09:00:00Z`,
      blob: null,
      text: `${s.t}. Customer contract between DAFA and ${cp?.name ?? ''}.`,
    });
  });

  const role = (r: NonNullable<ApprovalRule['stages'][number]['approvers'][number]['role']>) => ({ userId: null, role: r });
  db.approvalRules.push(
    { id: seedId(G.rule, 1), name: 'Sell side under DKK 5m', entityId: null, typeId: null, departmentId: null, side: 'Sell', minValue: null, maxValue: 5_000_000, priority: 0, stages: [{ order: 1, approvers: [role('DepartmentHead')] }] },
    { id: seedId(G.rule, 2), name: 'Sell side DKK 5m and over', entityId: null, typeId: null, departmentId: null, side: 'Sell', minValue: 5_000_000, maxValue: null, priority: 0, stages: [{ order: 1, approvers: [role('DepartmentHead'), role('Legal')] }, { order: 2, approvers: [role('GroupCFO')] }] },
  );
  return db;
}
