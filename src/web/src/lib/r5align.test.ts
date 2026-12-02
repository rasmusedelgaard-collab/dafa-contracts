// Release 5 alignment with the real API (docs/REVIEW_ALIGNMENT_R5.md): the client sends what the
// controllers read, and the mock answers as the API does where the two were found to differ.
import { afterEach, describe, expect, it, vi } from 'vitest';
import { ApiError } from '../api/api';
import { createHttpApi } from '../api/client';
import { createMockApi, type MockApi } from '../api/mock/mockApi';
import { canonicalFieldKey, fillTemplate, templateValues } from '../api/mock/templateFields';
import { DEP, ENT, TYP, USER, departmentId, entityId, typeId } from '../api/mock/seed';
import { R5_PROBLEMS, type CustomFieldDef, type Id } from '../api/types';
import { coverCycle } from './cover';
import { outboxEventOptions, recipientOf } from './outbox';
import { TEMPLATE_ID_FIELDS, templateAmount, templateFieldValues } from './templateValues';
import { emptyDraft } from './validation';

const TODAY = '2026-11-22';
const SUPPLIER_1 = '00000005-0000-4000-8000-000000000001';
const as = (userId: Id): MockApi => createMockApi({ today: TODAY, userId });

async function problemOf(p: Promise<unknown>): Promise<{ status: number; type?: string; detail?: string; errors?: Record<string, string[]> }> {
  try {
    await p;
    return { status: 200 };
  } catch (e) {
    if (e instanceof ApiError) return { status: e.status, type: e.problem.type, detail: e.problem.detail, errors: e.problem.errors };
    throw e;
  }
}

afterEach(() => vi.unstubAllGlobals());

/** Records what the fetch client sends. */
function recordFetch(answer: unknown = {}, status = 200) {
  const calls: { url: string; method: string; body: unknown }[] = [];
  vi.stubGlobal(
    'fetch',
    vi.fn(async (url: string, init?: RequestInit) => {
      calls.push({ url, method: init?.method ?? 'GET', body: typeof init?.body === 'string' ? JSON.parse(init.body) : undefined });
      return new Response(status === 204 ? null : JSON.stringify(answer), { status, headers: { 'content-type': 'application/json' } });
    }),
  );
  return calls;
}

describe('H1: a document from a template gets every field the form has', () => {
  const custom: CustomFieldDef[] = [
    { id: 'cf1', key: 'costCentre', label: 'Cost centre', type: 'Text', contractTypeIds: [], required: false, helpText: null, order: 1, options: [], showInRegister: false, showInFilters: false, isActive: true },
    { id: 'cf2', key: 'esg', label: 'ESG clause', type: 'YesNo', contractTypeIds: [], required: false, helpText: null, order: 2, options: [], showInRegister: false, showInFilters: false, isActive: true },
    { id: 'cf3', key: 'old', label: 'Retired', type: 'Text', contractTypeIds: [], required: false, helpText: null, order: 3, options: [], showInRegister: false, showInFilters: false, isActive: false },
    { id: 'cf4', key: 'sponsor', label: 'Sponsor', type: 'Person', contractTypeIds: [], required: false, helpText: null, order: 4, options: [], showInRegister: false, showInFilters: false, isActive: true },
  ];
  const draft = emptyDraft({
    title: 'Gaskets 2027', counterpartyName: 'Test Supplier ApS', supplierId: SUPPLIER_1, typeId: typeId(TYP.direct), entityId: entityId(ENT.dafa), departmentId: departmentId(DEP.purchasing),
    ownerId: USER.jon, delegateId: USER.cam, responsibleId: '', startDate: '2027-01-01', endDate: '2027-12-31', noticePeriodDays: '90', autoRenew: true, renewalMonths: '12',
    annualValue: '1250000.5', totalValue: '', currency: 'EUR', paymentTerms: 'Net 45 days', governingLaw: 'Danish law', changeOfControl: false, summary: 'Seals',
    customFields: { costCentre: '4410', esg: true, old: 'gone', sponsor: USER.met },
  });
  const fields = templateFieldValues(draft, { entityName: 'DAFA A/S', customFields: custom, userName: (id) => (id === USER.met ? 'Mette Kjær' : undefined) });

  it('sends the dotted keys of the placeholder list, not only the nine flat names of release 2', () => {
    expect(fields).toMatchObject({
      title: 'Gaskets 2027',
      'contract.title': 'Gaskets 2027',
      'contract.summary': 'Seals',
      'contract.paymentTerms': 'Net 45 days',
      'contract.governingLaw': 'Danish law',
      'contract.autoRenew': 'Yes',
      'contract.changeOfControl': 'No',
      'contract.renewalMonths': '12',
      'contract.noticePeriodDays': '90',
      'contract.currency': 'EUR',
      'contract.annualValue': '1,250,000.5',
      'contract.totalValue': '',
      'entity.name': 'DAFA A/S',
      'counterparty.name': 'Test Supplier ApS',
    });
    // Dates as the user reads them; the notice deadline is calculated here (end date minus 90 days).
    expect(fields['contract.startDate']).toMatch(/2027/);
    expect(fields['contract.startDate']).not.toBe('');
    expect(fields['contract.noticeDeadline']).toMatch(/2027/);
    expect(templateFieldValues({ ...draft, openEnded: true }, { customFields: [], userName: () => undefined })).toMatchObject({ 'contract.endDate': 'further notice', 'contract.noticeDeadline': '' });
  });

  it('sends the ids the server completes names, e-mail, title and VAT number from, and leaves out the empty ones', () => {
    expect(fields).toMatchObject({ entityId: entityId(ENT.dafa), departmentId: departmentId(DEP.purchasing), typeId: typeId(TYP.direct), supplierId: SUPPLIER_1, ownerId: USER.jon, delegateId: USER.cam });
    expect(fields).not.toHaveProperty('responsibleId');
    expect([...TEMPLATE_ID_FIELDS]).toEqual(['entityId', 'departmentId', 'typeId', 'supplierId', 'ownerId', 'delegateId', 'responsibleId']);
  });

  it('sends active custom fields as custom.<key>, readable', () => {
    expect(fields).toMatchObject({ 'custom.costCentre': '4410', 'custom.esg': 'Yes', 'custom.sponsor': 'Mette Kjær' });
    expect(fields).not.toHaveProperty('custom.old');
  });

  it('writes amounts the way the server reads them back for the DKK fields', () => {
    expect(templateAmount('1250000')).toBe('1,250,000');
    expect(templateAmount('1 250 000.50')).toBe('1,250,000.5');
    expect(templateAmount('')).toBe('');
    expect(templateAmount('abc')).toBe('');
  });

  it('the client posts them to intake/from-template unchanged', async () => {
    const calls = recordFetch({ uploadId: 'u1', fileName: 'x.docx' });
    await createHttpApi().fromTemplate({ templateId: 't1', fields });
    expect(calls[0]).toMatchObject({ url: '/api/intake/from-template', method: 'POST', body: { templateId: 't1', fields } });
  });

  it('the mock fills dotted keys, older names and the rows behind the ids, as the API does', async () => {
    const api = as(USER.jon);
    const template = api.db.templates[0]!;
    template.body = 'T={{contract.title}} | old={{title}} | owner={{owner.name}} <{{owner.email}}> | delegate={{delegate.name}} | dept={{department.name}} | type={{contract.type}} | party={{counterparty.name}} | cc={{custom.costCentre}} | alias={{cf.costCentre}} | by={{user.name}} | none={{responsible.name}} | id={{ownerId}}';
    const made = await api.fromTemplate({ templateId: template.id, fields });
    expect(made.fileName).toContain('Test Supplier ApS');
    const upload = api.db.uploads.find((u) => u.id === made.uploadId)!;
    const text = await upload.blob.text();
    expect(text).toContain('T=Gaskets 2027 | old=Gaskets 2027');
    expect(text).toContain('owner=Jonas Bak <jonas.bak@dafa.example>');
    expect(text).toContain('delegate=Camilla Frost');
    expect(text).toContain('dept=Purchasing');
    expect(text).toContain('party=Test Supplier ApS');
    expect(text).toContain('cc=4410 | alias=4410');
    expect(text).toContain('by=Jonas Bak');
    // Not filled: no responsible person; an id is never a value.
    expect(text).toContain('none=[responsible.name]');
    expect(text).toContain('id=[ownerId]');
    expect(text).not.toContain(USER.jon);
  });

  it('resolves older names to the dotted key and lets a filled value win over an empty one', () => {
    expect(canonicalFieldKey('title')).toBe('contract.title');
    expect(canonicalFieldKey('Counterparty')).toBe('counterparty.name');
    expect(canonicalFieldKey('cf.costCentre')).toBe('custom.costCentre');
    expect(canonicalFieldKey('somethingElse')).toBe('somethingElse');
    const values = templateValues({ title: '', 'contract.title': 'A', ownerId: 'x', 'owner.name': '' }, { owner: { name: 'Jonas Bak', email: 'j@x' }, appName: 'App', userName: 'Me', today: TODAY });
    expect(values).toMatchObject({ 'contract.title': 'A', 'owner.name': 'Jonas Bak', 'owner.email': 'j@x', 'app.name': 'App', today: TODAY });
    expect(values).not.toHaveProperty('ownerId');
    expect(fillTemplate('{{ contract.title }} {{missing}}', values)).toBe('A [missing]');
  });
});

describe('M1: the legacy "replace every cover" route is gone', () => {
  it('the client has no call for PUT admin/holiday-cover; cover is changed through the cover routes', async () => {
    const http = createHttpApi();
    expect(http.admin).not.toHaveProperty('updateHolidayCover');
    expect(as(USER.pet).admin).not.toHaveProperty('updateHolidayCover');
    const calls = recordFetch({});
    await http.createCover({ userId: 'u', deputyId: 'd', from: '2026-12-01', to: '2026-12-05', note: null });
    await http.updateCover('c1', { userId: 'u', deputyId: 'd', from: '2026-12-01', to: '2026-12-06' });
    await http.getCover({ scope: 'mine', includePast: true });
    await http.getTeamCover();
    expect(calls.map((c) => `${c.method} ${c.url}`)).toEqual(['POST /api/cover', 'PUT /api/cover/c1', 'GET /api/cover?scope=mine&includePast=true', 'GET /api/cover/team']);
    expect(calls[0]?.body).toEqual({ userId: 'u', deputyId: 'd', from: '2026-12-01', to: '2026-12-05', note: null });
  });

  it('the legacy list can still be read by an administrator', async () => {
    const api = as(USER.pet);
    await api.createCover({ userId: USER.jon, deputyId: USER.met, from: '2026-12-21', to: '2026-12-28' });
    expect((await api.admin.getHolidayCover()).map((h) => h.userId)).toContain(USER.jon);
  });
});

describe('M3: the mock answers as the API does for cover', () => {
  const period = { from: '2026-12-21', to: '2026-12-28' };

  it('canManageTeamCover follows the function (administrator, department head, entity manager), and the team list may then be empty', async () => {
    // Anna manages DAFA Sverige AB; nobody has that entity as home entity in the seed.
    const anna = as(USER.ann);
    expect((await anna.getMe()).canManageTeamCover).toBe(true);
    expect((await anna.devLogin(USER.ann)).canManageTeamCover).toBe(true);
    const team = await anna.getTeamCover();
    expect(team.all).toBe(false);
    expect(team.entities.length).toBe(1);
    expect((await as(USER.jon).getMe()).canManageTeamCover).toBe(false);
    expect((await problemOf(as(USER.jon).getTeamCover())).status).toBe(403);
  });

  it("someone else's cover is reported as missing (404); the deputy sees it but may not change it (403)", async () => {
    const api = as(USER.jon);
    const mine = await api.createCover({ userId: USER.jon, deputyId: USER.cam, ...period });
    // Søren (IT) neither manages Jonas nor is his deputy.
    await api.devLogin(USER.sor);
    expect((await problemOf(api.deleteCover(mine.id))).status).toBe(404);
    expect((await problemOf(api.updateCover(mine.id, { userId: USER.jon, deputyId: USER.sor, ...period }))).status).toBe(404);
    await api.devLogin(USER.cam);
    expect(await problemOf(api.deleteCover(mine.id))).toMatchObject({ status: 403, type: R5_PROBLEMS.notPermitted });
    expect(await problemOf(api.updateCover(mine.id, { userId: USER.jon, deputyId: USER.cam, from: '2026-12-21', to: '2026-12-29' }))).toMatchObject({ status: 403, type: R5_PROBLEMS.notPermitted });
    // The department head may.
    await api.devLogin(USER.met);
    await api.deleteCover(mine.id);
    expect((await problemOf(api.deleteCover(mine.id))).status).toBe(404);
  });

  it('a deputy chain that leads back to the person in the same period is refused at the deputy field', async () => {
    const api = as(USER.jon);
    await api.createCover({ userId: USER.jon, deputyId: USER.cam, ...period });
    await api.devLogin(USER.cam);
    const loop = await problemOf(api.createCover({ userId: USER.cam, deputyId: USER.jon, from: '2026-12-24', to: '2026-12-30' }));
    expect(loop.status).toBe(400);
    expect(loop.errors?.deputyId?.[0]).toMatch(/Jonas Bak is away in that period with Camilla Frost as deputy/);
    // Outside the period there is no loop.
    expect((await api.createCover({ userId: USER.cam, deputyId: USER.jon, from: '2027-01-05', to: '2027-01-09' })).deputyName).toBe('Jonas Bak');
  });

  it('coverCycle follows the chain through others and stops where it ends', () => {
    const a = { userId: 'a', deputyId: 'b', from: '2026-12-01', to: '2026-12-10' };
    expect(coverCycle(a, [])).toBeNull();
    expect(coverCycle(a, [{ userId: 'b', deputyId: 'a', from: '2026-12-05', to: '2026-12-06' }])).toBe('b');
    expect(coverCycle(a, [{ userId: 'b', deputyId: 'c', from: '2026-12-05', to: '2026-12-06' }, { userId: 'c', deputyId: 'a', from: '2026-12-09', to: '2026-12-20' }])).toBe('c');
    expect(coverCycle(a, [{ userId: 'b', deputyId: 'c', from: '2026-12-05', to: '2026-12-06' }, { userId: 'c', deputyId: 'd', from: '2026-12-09', to: '2026-12-20' }])).toBeNull();
    expect(coverCycle(a, [{ userId: 'b', deputyId: 'a', from: '2026-12-11', to: '2026-12-12' }])).toBeNull();
  });
});

describe('shared views and drafts: the UI offers what the API allows', () => {
  it('a shared view can be created by a contract owner or an administrator only; a reader keeps personal views', async () => {
    const reader = as(USER.emm);
    const view = { name: 'Mine', columns: ['contract' as const], query: {}, isDefault: false };
    expect((await problemOf(reader.createView({ ...view, scope: 'Shared' }))).status).toBe(403);
    const personal = await reader.createView({ ...view, scope: 'Personal' });
    expect(personal.canEdit).toBe(true);
    expect((await problemOf(reader.updateView(personal.id, { ...view, scope: 'Shared' }))).status).toBe(403);
    const shared = await as(USER.jon).createView({ ...view, name: 'Team', scope: 'Shared' });
    expect(shared).toMatchObject({ scope: 'Shared', ownerName: 'Jonas Bak', canEdit: true });
  });

  it('shared views are audited as view.created, view.updated and view.deleted; personal views are not', async () => {
    const api = as(USER.jon);
    const view = { name: 'Team', columns: ['contract' as const], query: {}, isDefault: false };
    const shared = await api.createView({ ...view, scope: 'Shared' });
    await api.updateView(shared.id, { ...view, name: 'Team 2', scope: 'Shared' });
    await api.deleteView(shared.id);
    const personal = await api.createView({ ...view, scope: 'Personal' });
    await api.deleteView(personal.id);
    expect(api.db.audit.filter((a) => a.action.startsWith('view.')).map((a) => a.action)).toEqual(['view.created', 'view.updated', 'view.deleted']);
  });

  it('the creator of a draft who is not a contract owner any more can read and delete it, not edit it', async () => {
    const api = as(USER.cam);
    const draft = await api.createContract({
      title: 'Draft for Jonas', typeId: typeId(TYP.direct), supplierId: SUPPLIER_1, counterpartyName: 'Test Supplier ApS', entityId: entityId(ENT.dafa), departmentId: departmentId(DEP.it),
      ownerId: USER.sor, delegateId: null, responsibleId: null, reminderRecipient: 'Owner', startDate: '2027-01-01', endDate: '2027-12-31', noticePeriodDays: 90, autoRenew: false, renewalMonths: null,
      annualValue: 1000, totalValue: null, currency: 'DKK', paymentTerms: null, priceAdjustment: null, priceAdjustmentDate: null, governingLaw: null, liabilityCap: null, exclusivity: null, changeOfControl: false, summary: null,
    });
    expect((await api.getContract(draft.id)).canEdit).toBe(true);
    api.db.users.find((u) => u.id === USER.cam)!.roles = ['Reader'];
    const seen = await api.getContract(draft.id);
    expect(seen).toMatchObject({ canEdit: false, canDelete: true });
    await api.deleteContract(draft.id);
    expect((await problemOf(api.getContract(draft.id))).status).toBe(404);
  });
});

describe('outbox: rows whose recipient is not a user', () => {
  it('the API sends an empty name; the UI shows the address', async () => {
    const api = as(USER.pet);
    await api.admin.getOutboxMessages();
    api.db.outbox.push({ id: 'orphan', createdAt: `${TODAY}T08:00:00Z`, toUserId: 'nobody', subject: 'Old message', body: 'Body', channel: 'Mail', contractId: null });
    const row = (await api.admin.getOutboxMessages({ q: 'Old message' })).items[0]!;
    expect(row.recipientName).toBe('');
    expect(recipientOf(row)).toBe('Unknown recipient');
    expect(recipientOf({ recipientName: '', recipientEmail: 'x@dafa.example' })).toBe('x@dafa.example');
    expect(recipientOf({ recipientName: 'Mette Kjær', recipientEmail: 'x@dafa.example' })).toBe('Mette Kjær');
    expect((await problemOf(api.admin.resendOutboxMessage('orphan'))).status).toBe(409);
  });

  it('the event filter also offers Digest and Other, which the API accepts', () => {
    expect(outboxEventOptions([{ event: 'Mention', label: 'Mention' }]).map((o) => o.value)).toEqual(['Mention', 'Digest', 'Other']);
  });
});
