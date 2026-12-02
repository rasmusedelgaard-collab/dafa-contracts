// Release 5 logic: notification grid, cover rules, audit values, form fields, floating popups.
import { afterEach, describe, expect, it } from 'vitest';
import type { AuditEvent, TemplateFieldCatalog } from '../api/types';
import { buildTemplateFields } from '../api/mock/templateFields';
import { place } from '../components/Floating';
import { auditCsvRows, describeChange, formatAuditValue, summarizeChanges } from './audit';
import { canApprove, canManageCoverFor, coverState, coversOverlap, validateCover, type CoverPerson } from './cover';
import { toCsvText } from './csv';
import { setDisplayFormats } from './displayFormat';
import { EMAIL_CSP, emailSrcDoc } from './emailFrame';
import { columnState, setAll, setCell, setColumn, toPayload, type PrefEvent } from './notificationGrid';
import { groupFields, matchesField, templateFieldsCsv } from './templateFields';

afterEach(() => setDisplayFormats('d MMM yyyy', 'en-GB'));

describe('notification grid: select all / clear all (item 1)', () => {
  const events: PrefEvent[] = [
    { event: 'NoticeReminder', label: 'Notice', email: true, inApp: false, emailAllowed: true, inAppAllowed: true },
    { event: 'Escalation', label: 'Escalation', email: false, inApp: false, emailAllowed: true, inAppAllowed: true },
    { event: 'ImportFinished', label: 'Import', email: false, inApp: true, emailAllowed: false, inAppAllowed: true },
  ];

  it('selects and clears one channel column without touching the other', () => {
    const all = setColumn(events, 'email', true);
    expect(all.map((e) => e.email)).toEqual([true, true, false]);
    expect(all.map((e) => e.inApp)).toEqual([false, false, true]);
    expect(setColumn(all, 'email', false).map((e) => e.email)).toEqual([false, false, false]);
  });

  it('never turns on a cell the administrator has switched off', () => {
    expect(setAll(events, true).find((e) => e.event === 'ImportFinished')).toMatchObject({ email: false, inApp: true });
    expect(setCell(events, 'ImportFinished', 'email', true).find((e) => e.event === 'ImportFinished')?.email).toBe(false);
  });

  it('reports all / some / none over the cells that can be changed', () => {
    expect(columnState(events, 'email')).toBe('some');
    expect(columnState(setColumn(events, 'email', true), 'email')).toBe('all');
    expect(columnState(setAll(events, false), 'inApp')).toBe('none');
  });

  it('master select all turns every allowed cell on; clear all turns everything off; Teams is never sent on', () => {
    const on = setAll(events, true);
    expect(on.filter((e) => e.email).length).toBe(2);
    expect(on.every((e) => e.inApp)).toBe(true);
    expect(setAll(on, false).every((e) => !e.email && !e.inApp)).toBe(true);
    expect(toPayload([{ ...events[0]!, teams: true }])[0]?.teams).toBe(false);
  });

  it('treats a missing "allowed" flag (older API) as allowed', () => {
    expect(setColumn([{ event: 'Mention', label: 'Mention', email: false, inApp: false }], 'email', true)[0]?.email).toBe(true);
  });
});

describe('vacation cover rules (item 2)', () => {
  const users: CoverPerson[] = [
    { id: 'head', name: 'Head', roles: ['Approver'], departmentIds: ['d1'], isActive: true },
    { id: 'member', name: 'Member', roles: ['ContractOwner'], departmentIds: ['d1'], isActive: true, entityId: 'e1' },
    { id: 'other', name: 'Other', roles: ['Approver'], departmentIds: ['d2'], isActive: true, entityId: 'e2' },
    { id: 'gone', name: 'Gone', roles: ['Approver'], departmentIds: ['d1'], isActive: false },
    { id: 'admin', name: 'Admin', roles: ['Admin'], departmentIds: [], isActive: true },
  ];
  const base = { users, existing: [{ id: 'c1', userId: 'member', from: '2026-12-20', to: '2027-01-03' }], today: '2026-12-01' };

  it('everyone manages their own cover; heads their members; entity managers their entity; admins everyone', () => {
    const member = users[1]!;
    const other = users[2]!;
    expect(canManageCoverFor({ id: 'member', roles: ['ContractOwner'], managedEntityIds: [] }, member)).toBe(true);
    expect(canManageCoverFor({ id: 'member', roles: ['ContractOwner'], managedEntityIds: [] }, other)).toBe(false);
    expect(canManageCoverFor({ id: 'head', roles: ['Approver'], headOfDepartmentIds: ['d1'], managedEntityIds: [] }, member)).toBe(true);
    expect(canManageCoverFor({ id: 'head', roles: ['Approver'], headOfDepartmentIds: ['d1'], managedEntityIds: [] }, other)).toBe(false);
    expect(canManageCoverFor({ id: 'mgr', roles: ['Approver'], managedEntityIds: ['e2'] }, other)).toBe(true);
    expect(canManageCoverFor({ id: 'mgr', roles: ['Approver'], managedEntityIds: ['e2'] }, member)).toBe(false);
    expect(canManageCoverFor({ id: 'admin', roles: ['Admin'], managedEntityIds: [] }, other)).toBe(true);
    // Being a member of the same department is not enough.
    expect(canManageCoverFor({ id: 'peer', roles: ['Approver'], headOfDepartmentIds: [], managedEntityIds: [] }, member)).toBe(false);
  });

  it('refuses self, an inactive deputy, a missing deputy and wrong dates', () => {
    expect(validateCover({ userId: 'head', deputyId: 'head', from: '2026-12-10', to: '2026-12-12' }, base).errors.deputyId).toMatch(/themselves/);
    expect(validateCover({ userId: 'head', deputyId: 'gone', from: '2026-12-10', to: '2026-12-12' }, base).errors.deputyId).toMatch(/active/);
    expect(validateCover({ userId: 'head', deputyId: null, from: '2026-12-10', to: '2026-12-12' }, base).errors.deputyId).toBeDefined();
    expect(validateCover({ userId: 'head', deputyId: 'other', from: '2026-12-12', to: '2026-12-10' }, base).errors.to).toMatch(/on or after/);
    expect(validateCover({ userId: 'head', deputyId: 'other', from: '2026-11-01', to: '2026-11-10' }, base).errors.to).toMatch(/already ended/);
    expect(validateCover({ userId: 'head', deputyId: 'other', from: '2026-12-10', to: '2028-01-10' }, base).errors.to).toMatch(/one year/);
    expect(validateCover({ userId: 'head', deputyId: 'other', from: '', to: '' }, base).errors).toMatchObject({ from: expect.any(String), to: expect.any(String) });
  });

  it('refuses an overlapping period for the same person, but not for someone else or the cover being edited', () => {
    const clash = validateCover({ userId: 'member', deputyId: 'head', from: '2027-01-03', to: '2027-01-10' }, base);
    expect(clash.overlap?.id).toBe('c1');
    expect(clash.errors.to).toMatch(/already has cover from 2026-12-20 to 2027-01-03/);
    expect(validateCover({ userId: 'member', deputyId: 'head', from: '2027-01-04', to: '2027-01-10' }, base).errors).toEqual({});
    expect(validateCover({ userId: 'head', deputyId: 'other', from: '2026-12-25', to: '2026-12-28' }, base).errors).toEqual({});
    expect(validateCover({ userId: 'member', deputyId: 'head', from: '2026-12-22', to: '2027-01-05' }, { ...base, editingId: 'c1' }).errors).toEqual({});
    expect(coversOverlap({ from: '2026-01-01', to: '2026-01-05' }, { from: '2026-01-05', to: '2026-01-09' })).toBe(true);
  });

  it('warns (does not refuse) when the deputy cannot approve', () => {
    const r = validateCover({ userId: 'head', deputyId: 'member', from: '2026-12-10', to: '2026-12-12' }, base);
    expect(r.errors).toEqual({});
    expect(r.warning).toMatch(/Member cannot approve.*will not be rerouted/);
    expect(validateCover({ userId: 'head', deputyId: 'other', from: '2026-12-10', to: '2026-12-12' }, base).warning).toBeNull();
    expect(canApprove(users[3])).toBe(false);
    expect(canApprove(users[4])).toBe(true);
  });

  it('knows current, upcoming and past cover', () => {
    expect(coverState({ from: '2026-12-01', to: '2026-12-05' }, '2026-12-01')).toBe('Current');
    expect(coverState({ from: '2026-12-02', to: '2026-12-05' }, '2026-12-01')).toBe('Upcoming');
    expect(coverState({ from: '2026-11-02', to: '2026-11-30' }, '2026-12-01')).toBe('Past');
  });
});

describe('audit values: from and to (item 9)', () => {
  it('formats dates, money with separators, numbers, yes/no, names and lists per the General settings', () => {
    setDisplayFormats('dd-MM-yyyy', 'da-DK');
    expect(formatAuditValue('2027-03-31', { type: 'date' })).toBe('31-03-2027');
    expect(formatAuditValue('1250000.5', { type: 'money', currency: 'DKK' })).toBe('DKK 1.250.000,5');
    expect(formatAuditValue('1250000', { type: 'money' })).toBe('1.250.000');
    expect(formatAuditValue('90', { type: 'number' })).toBe('90');
    expect(formatAuditValue('true', { type: 'bool' })).toBe('Yes');
    expect(formatAuditValue('No', { type: 'bool' })).toBe('No');
    expect(formatAuditValue('Mette Kjær', { type: 'ref' })).toBe('Mette Kjær');
    expect(formatAuditValue('Reader; Approver', { type: 'list' })).toBe('Reader, Approver');
    expect(formatAuditValue(null, { type: 'date' })).toBe('–');
    expect(formatAuditValue('', { type: 'text' })).toBe('–');
    // A value that is not in the canonical format is shown as it is, never as "Invalid date".
    expect(formatAuditValue('Open-ended', { type: 'date' })).toBe('Open-ended');
    setDisplayFormats('d MMM yyyy', 'en-GB');
    expect(formatAuditValue('1250000', { type: 'money', currency: 'EUR' })).toBe('EUR 1,250,000');
  });

  it('describes and summarizes changes', () => {
    setDisplayFormats('dd-MM-yyyy', 'da-DK');
    const changes = [
      { field: 'endDate', label: 'End date', from: '2027-03-31', to: '2028-03-31', type: 'date' as const },
      { field: 'ownerId', label: 'Owner', from: 'Jonas Bak', to: 'Mette Kjær', type: 'ref' as const },
      { field: 'autoRenew', label: 'Automatic renewal', from: null, to: 'true', type: 'bool' as const },
    ];
    expect(describeChange(changes[0]!)).toBe('End date: 31-03-2027 → 31-03-2028');
    expect(describeChange(changes[2]!)).toBe('Automatic renewal: – → Yes');
    expect(summarizeChanges(changes)).toBe('End date, Owner and 1 more');
    expect(summarizeChanges([])).toBe('');
  });

  it('exports one CSV row per change, with from and to, and one row for an event without changes', () => {
    const events: AuditEvent[] = [
      { id: '1', at: '2026-12-01T10:00:00Z', who: 'Mette Kjær', action: 'ContractUpdated', actionLabel: 'Contract updated', area: 'Contract', contractId: 'c', contractNo: 'C-2026-0001', contractTitle: 'Supply', subject: null, text: 'Details updated', changes: [
        { field: 'endDate', label: 'End date', from: '2027-03-31', to: '2028-03-31', type: 'date' },
        { field: 'annualValue', label: 'Annual value', from: null, to: '400000', type: 'money', currency: 'DKK' },
      ] },
      { id: '2', at: '2026-12-01T09:00:00Z', who: 'System', action: 'ReminderSent', contractId: null, contractTitle: null, text: 'Reminder sent', changes: [] },
    ];
    const rows = auditCsvRows(events);
    expect(rows).toHaveLength(3);
    expect(rows[0]).toEqual(['2026-12-01T10:00:00Z', 'Mette Kjær', 'Contract', 'Contract updated', 'C-2026-0001', 'Supply', '', 'End date', '2027-03-31', '2028-03-31', 'Details updated']);
    expect(rows[1]?.slice(7, 10)).toEqual(['Annual value', '', '400000']);
    expect(rows[2]?.slice(7, 10)).toEqual(['', '', '']);
  });
});

describe('CSV for Excel', () => {
  it('has a BOM, semicolons, CRLF, quotes and a guard against formulas', () => {
    const csv = toCsvText(['A', 'B'], [['x;y', 'say "hi"'], ['=SUM(A1)', '-12'], [null, 5]]);
    expect(csv.charCodeAt(0)).toBe(0xfeff);
    expect(csv.slice(1).split('\r\n')).toEqual(['"A";"B"', '"x;y";"say ""hi"""', '"\'=SUM(A1)";"-12"', '"";"5"', '']);
  });
});

describe('template form fields (item 11)', () => {
  const catalog: TemplateFieldCatalog = buildTemplateFields(
    [
      { id: 'cf1', key: 'costCentre', label: 'Cost centre', type: 'Text', contractTypeIds: [], required: false, helpText: 'Where the cost is booked.', order: 0, options: [], showInRegister: false, showInFilters: false, isActive: true },
      { id: 'cf2', key: 'riskLevel', label: 'Risk level', type: 'Choice', contractTypeIds: ['t1'], required: false, helpText: null, order: 1, options: ['Low', 'High'], showInRegister: false, showInFilters: false, isActive: true },
      { id: 'cf3', key: 'old', label: 'Old field', type: 'Text', contractTypeIds: [], required: false, helpText: null, order: 2, options: [], showInRegister: false, showInFilters: false, isActive: false },
    ],
    [{ id: 't1', name: 'NDA' }],
    '2026-12-02T08:00:00Z',
  );

  it('lists standard, people, entity, counterparty, date, value, signature and active custom fields with a placeholder each', () => {
    const keys = catalog.fields.map((f) => f.key);
    for (const k of ['contract.title', 'contract.startDate', 'contract.annualValue', 'owner.name', 'entity.name', 'counterparty.name', 'signature.dafa.name', 'custom.costCentre', 'custom.riskLevel']) expect(keys).toContain(k);
    expect(keys).not.toContain('custom.old');
    expect(catalog.fields.every((f) => f.placeholder === `{{${f.key}}}` && f.label && f.description && f.example)).toBe(true);
    expect(catalog.fields.find((f) => f.key === 'contract.title')?.aliases).toEqual(['title']);
    expect(catalog.fields.find((f) => f.key === 'custom.riskLevel')).toMatchObject({ type: 'Choice', example: 'Low', contractTypeIds: ['t1'], contractTypeNames: ['NDA'], source: 'Custom' });
  });

  it('searches every word over key, label, description and aliases, and groups in the catalog order', () => {
    const title = catalog.fields.find((f) => f.key === 'contract.title')!;
    expect(matchesField(title, 'TITLE contract')).toBe(true);
    expect(matchesField(title, 'title owner')).toBe(false);
    expect(groupFields(catalog, 'vat').flatMap((g) => g.fields.map((f) => f.key))).toEqual(['counterparty.vatNo']);
    expect(groupFields(catalog).map((g) => g.key)).toEqual(['Contract', 'Dates', 'Values', 'People', 'Entity', 'Counterparty', 'Custom', 'Signature', 'System']);
    expect(groupFields(catalog, '', 'Custom').map((g) => g.fields.length)).toEqual([2]);
    // A contract type filter keeps the fields for every type and those for that type.
    expect(groupFields(catalog, '', 'Custom', 'other').flatMap((g) => g.fields.map((f) => f.key))).toEqual(['custom.costCentre']);
  });

  it('exports the shown fields as Excel-compatible CSV', () => {
    const csv = templateFieldsCsv(groupFields(catalog, 'cost centre'));
    const lines = csv.slice(1).trim().split('\r\n');
    expect(lines[0]).toBe('"Group";"Placeholder";"Label";"Type";"Example";"Description";"Contract types";"Also filled as"');
    expect(lines).toHaveLength(2);
    expect(lines[1]).toBe('"Custom fields";"{{custom.costCentre}}";"Cost centre";"Text";"Text";"Where the cost is booked.";"All";"{{cf.costCentre}}"');
    expect(templateFieldsCsv(groupFields(catalog)).split('\r\n').length - 2).toBe(catalog.fields.length);
  });
});

describe('e-mail frame', () => {
  it('puts a content security policy first in the document so nothing runs or loads', () => {
    const doc = emailSrcDoc('<!doctype html><html><head><title>x</title></head><body><script>alert(1)</script></body></html>');
    expect(doc.indexOf('Content-Security-Policy')).toBeLessThan(doc.indexOf('<title>'));
    expect(EMAIL_CSP).toContain("default-src 'none'");
    expect(EMAIL_CSP).not.toMatch(/script-src|unsafe-eval|https:/);
    expect(emailSrcDoc('<p>plain</p>')).toMatch(/^<!doctype html><html><head><meta http-equiv="Content-Security-Policy"/);
  });
});

describe('floating popup placement (item 4)', () => {
  const view = { top: 0, bottom: 800, left: 0, right: 390 };

  it('opens below the trigger with the trigger width when there is room', () => {
    const p = place({ top: 100, bottom: 144, left: 20, right: 370, width: 350 }, view);
    expect(p.placement).toBe('bottom');
    expect(p.style).toMatchObject({ position: 'fixed', top: 148, left: 20, width: 350, maxHeight: 300 });
  });

  it('flips above when there is little room below and more above', () => {
    const p = place({ top: 700, bottom: 744, left: 20, right: 370, width: 350 }, view);
    expect(p.placement).toBe('top');
    expect(p.style.top).toBeUndefined();
    expect(p.style.maxHeight).toBe(300);
  });

  it('shrinks to the room there is and scrolls inside', () => {
    const p = place({ top: 300, bottom: 344, left: 20, right: 370, width: 350 }, { ...view, bottom: 500 });
    expect(p.placement).toBe('top');
    expect(p.style.maxHeight).toBeLessThan(300);
    expect(p.style.maxHeight).toBeGreaterThanOrEqual(96);
  });

  it('shifts sideways to stay inside the viewport', () => {
    const p = place({ top: 100, bottom: 136, left: 300, right: 380, width: 80 }, view, { minWidth: 260 });
    expect(p.style.width).toBe(260);
    expect(p.style.left).toBe(390 - 8 - 260);
    expect(place({ top: 100, bottom: 136, left: -40, right: 40, width: 80 }, view, { minWidth: 260 }).style.left).toBe(8);
  });
});
