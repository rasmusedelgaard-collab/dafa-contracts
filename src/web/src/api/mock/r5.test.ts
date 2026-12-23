// Release 5 mock rules (docs/CONTRACT_V5.md): cover, drafts, shared views, audit from/to,
// outbox with HTML, template fields, Teams dropped.
import { describe, expect, it } from 'vitest';
import { ApiError } from '../api';
import { R5_PROBLEMS, type ContractInput, type Id } from '../types';
import { createMockApi, type MockApi } from './mockApi';
import { DEP, ENT, TYP, USER, departmentId, entityId, typeId } from './seed';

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

function input(overrides: Partial<ContractInput> = {}): ContractInput {
  return {
    title: 'Release 5 draft', typeId: typeId(TYP.direct), supplierId: SUPPLIER_1, counterpartyName: 'Test Supplier ApS', entityId: entityId(ENT.dafa), departmentId: departmentId(DEP.purchasing),
    ownerId: USER.jon, delegateId: null, responsibleId: null, reminderRecipient: 'Owner', startDate: '2027-01-01', endDate: '2027-12-31', noticePeriodDays: 90, autoRenew: false, renewalMonths: null,
    annualValue: 400_000, totalValue: null, currency: 'DKK', paymentTerms: null, priceAdjustment: null, priceAdjustmentDate: null, governingLaw: null, liabilityCap: null, exclusivity: null, changeOfControl: false, summary: null,
    ...overrides,
  };
}

describe('vacation cover (item 2)', () => {
  it('a user sets, changes and cancels cover for their own absence', async () => {
    const api = as(USER.jon);
    const c = await api.createCover({ userId: USER.jon, deputyId: USER.met, from: '2026-12-21', to: '2027-01-03', note: 'Christmas' });
    expect(c).toMatchObject({ userName: 'Jonas Bak', deputyName: 'Mette Kjær', state: 'Upcoming', deputyCanApprove: true, canEdit: true, note: 'Christmas', createdByName: 'Jonas Bak' });
    expect((await api.getCover()).map((x) => x.id)).toEqual([c.id]);
    const changed = await api.updateCover(c.id, { userId: USER.jon, deputyId: USER.met, from: '2026-12-22', to: '2027-01-04' });
    expect(changed).toMatchObject({ from: '2026-12-22', to: '2027-01-04', note: null });
    await api.deleteCover(c.id);
    expect(await api.getCover()).toEqual([]);
  });

  it('a user cannot set cover for a colleague; a department head can for members only; an entity manager for their entity; an admin for everyone', async () => {
    const period = { from: '2026-12-21', to: '2026-12-28' };
    expect(await problemOf(as(USER.jon).createCover({ userId: USER.cam, deputyId: USER.met, ...period }))).toMatchObject({ status: 403, type: R5_PROBLEMS.notPermitted });
    // Mette heads Purchasing: Jonas and Camilla are members, Søren (IT) is not.
    const head = as(USER.met);
    expect((await head.createCover({ userId: USER.cam, deputyId: USER.jon, ...period })).userName).toBe('Camilla Frost');
    expect((await problemOf(head.createCover({ userId: USER.sor, deputyId: USER.jon, ...period }))).status).toBe(403);
    expect((await head.getMe()).canManageTeamCover).toBe(true);
    expect((await head.getMe()).headOfDepartmentIds).toEqual([departmentId(DEP.purchasing)]);
    expect((await as(USER.jon).getMe()).canManageTeamCover).toBe(false);
    // Admin: everyone.
    expect((await as(USER.pet).createCover({ userId: USER.sor, deputyId: USER.ras, ...period })).userName).toBe('Søren Dahl');
    // Anna manages DAFA Sverige AB: people whose home entity is that entity.
    const mgr = as(USER.ann);
    mgr.db.r4!.users[USER.emm] = { entityId: entityId(ENT.sverige), canSendForSignature: false, signatureEntityIds: [] };
    expect((await mgr.createCover({ userId: USER.emm, deputyId: USER.ann, ...period })).userName).toBe('Emma Nygaard');
    expect((await problemOf(mgr.createCover({ userId: USER.jon, deputyId: USER.ann, ...period }))).status).toBe(403);
  });

  it('the team view lists the people a manager may set cover for, with their cover, and is refused for others', async () => {
    const head = as(USER.met);
    await head.createCover({ userId: USER.jon, deputyId: USER.cam, from: '2026-11-20', to: '2026-11-30' });
    const team = await head.getTeamCover();
    expect(team.departments.map((d) => d.name)).toEqual(['Purchasing']);
    expect(team.people.map((p) => p.name)).toEqual(['Camilla Frost', 'Jonas Bak']);
    const jonas = team.people.find((p) => p.name === 'Jonas Bak')!;
    expect(jonas.covers).toHaveLength(1);
    expect(jonas.covers[0]).toMatchObject({ state: 'Current', deputyName: 'Camilla Frost', deputyCanApprove: false, canEdit: true });
    expect(await problemOf(as(USER.emm).getTeamCover())).toMatchObject({ status: 403, type: R5_PROBLEMS.notPermitted });
    expect((await as(USER.pet).getTeamCover()).all).toBe(true);
    expect((await problemOf(as(USER.jon).getCover({ scope: 'all' }))).status).toBe(403);
    // A member sees the cover a manager set for them, and may change it.
    await head.devLogin(USER.jon);
    expect((await head.getCover()).map((c) => c.canEdit)).toEqual([true]);
  });

  it('validates: active deputy, not self, dates, no overlap', async () => {
    const api = as(USER.pet);
    const ok = { userId: USER.jon, deputyId: USER.met, from: '2026-12-21', to: '2027-01-03' };
    expect((await problemOf(api.createCover({ ...ok, deputyId: USER.jon }))).errors?.deputyId?.[0]).toMatch(/themselves/);
    api.db.users.find((u) => u.id === USER.cam)!.isActive = false;
    expect((await problemOf(api.createCover({ ...ok, deputyId: USER.cam }))).errors?.deputyId?.[0]).toMatch(/active/);
    expect((await problemOf(api.createCover({ ...ok, to: '2026-12-01' }))).errors?.to?.[0]).toMatch(/on or after/);
    expect((await problemOf(api.createCover({ ...ok, from: '2026-10-01', to: '2026-10-05' }))).errors?.to?.[0]).toMatch(/already ended/);
    const first = await api.createCover(ok);
    const clash = await problemOf(api.createCover({ ...ok, from: '2027-01-03', to: '2027-01-10' }));
    expect(clash).toMatchObject({ status: 409, type: R5_PROBLEMS.coverOverlap });
    expect(clash.detail).toBe('Jonas Bak already has cover from 2026-12-21 to 2027-01-03.');
    // The same period for someone else is fine, and so is moving the existing one.
    expect((await api.createCover({ ...ok, userId: USER.sor })).userName).toBe('Søren Dahl');
    expect((await api.updateCover(first.id, { ...ok, to: '2027-01-05' })).to).toBe('2027-01-05');
    expect((await problemOf(api.updateCover(first.id, { ...ok, userId: USER.sor }))).errors?.userId).toBeDefined();
  });

  it('a deputy who cannot approve is saved with a warning flag and approvals are not rerouted to them', async () => {
    // Mette heads Purchasing and approves contracts under DKK 1m. With a reader as deputy the step stays with her.
    const api = as(USER.met);
    const c = await api.createCover({ userId: USER.met, deputyId: USER.emm, from: '2026-11-20', to: '2026-11-30' });
    expect(c).toMatchObject({ state: 'Current', deputyCanApprove: false, deputyIsActive: true });
    await api.devLogin(USER.jon);
    const a = await api.createContract(input({ title: 'Stays with Mette' }));
    await api.submitContract(a.id);
    const stepsA = api.db.approvals.find((x) => x.contractId === a.id)!.stages.flatMap((s) => s.steps);
    expect(stepsA.some((s) => s.approverId === USER.emm)).toBe(false);
    expect(stepsA.some((s) => s.approverId === USER.met)).toBe(true);
    // With a deputy who may approve, the step goes to the deputy.
    await api.devLogin(USER.met);
    await api.updateCover(c.id, { userId: USER.met, deputyId: USER.sor, from: '2026-11-20', to: '2026-11-30' });
    await api.devLogin(USER.jon);
    const b = await api.createContract(input({ title: 'Goes to Søren' }));
    await api.submitContract(b.id);
    const stepsB = api.db.approvals.find((x) => x.contractId === b.id)!.stages.flatMap((s) => s.steps);
    expect(stepsB.some((s) => s.approverId === USER.sor)).toBe(true);
  });

  it('writes audit events with from and to for cover changes', async () => {
    const api = as(USER.pet);
    const c = await api.createCover({ userId: USER.jon, deputyId: USER.met, from: '2026-12-21', to: '2027-01-03' });
    await api.updateCover(c.id, { userId: USER.jon, deputyId: USER.cam, from: '2026-12-21', to: '2027-01-03' });
    const log = await api.admin.getAudit({ action: ['cover.updated'] });
    expect(log.items).toHaveLength(1);
    expect(log.items[0]).toMatchObject({ area: 'Users', subject: 'Cover: Jonas Bak', actionLabel: 'Cover changed' });
    expect(log.items[0]?.changes).toEqual([{ field: 'deputyId', label: 'Deputy', from: 'Mette Kjær', to: 'Camilla Frost', type: 'ref' }]);
  });
});

describe('drafts on My work (item 7)', () => {
  it('lists my drafts as tasks of kind Draft: owner, delegate, responsible, or created by me', async () => {
    // Camilla owns a seeded draft.
    const cam = await as(USER.cam).getHome();
    const mine = cam.tasks.filter((t) => t.kind === 'Draft');
    expect(mine.map((t) => t.title)).toEqual(['Pallet supply agreement']);
    expect(mine[0]).toMatchObject({ pill: 'Draft', urgency: 'info', canDelete: true });
    expect(cam.draftsToFinish).toBe(1);
    // A draft is not listed as "missing data" as well.
    expect(cam.tasks.some((t) => t.kind === 'MissingData' && t.contractId === mine[0]?.contractId)).toBe(false);
    // Drafts do not count as decisions.
    expect(cam.decisionsThisWeek).toBe(cam.renewalsThisWeek + cam.approvalsWaiting);
  });

  it('the creator sees a draft they made for another owner, and loses it once it leaves Draft', async () => {
    const api = as(USER.cam);
    // Camilla creates a draft in Logistics (not her department) with Thomas as the owner.
    const created = await api.createContract(input({ title: 'Made for Thomas', ownerId: USER.tho, departmentId: departmentId(DEP.logistics) }));
    expect(created).toMatchObject({ createdById: USER.cam, createdByName: 'Camilla Frost', canDelete: true, canEdit: true });
    expect((await api.getHome()).tasks.filter((t) => t.kind === 'Draft').map((t) => t.title)).toContain('Made for Thomas');
    expect((await api.getContracts({ view: 'myDrafts' })).items.map((i) => i.title).sort()).toEqual(['Made for Thomas', 'Pallet supply agreement']);
    // Thomas (owner) sees it too; Jonas (same department as Camilla, not on it, not Logistics) does not.
    await api.devLogin(USER.tho);
    expect((await api.getHome()).tasks.some((t) => t.kind === 'Draft' && t.title === 'Made for Thomas')).toBe(true);
    await api.devLogin(USER.jon);
    expect((await api.getContracts({ view: 'myDrafts' })).items.some((i) => i.title === 'Made for Thomas')).toBe(false);
    expect((await problemOf(api.getContract(created.id))).status).toBe(404);
    // Once it is no longer a draft, the creator-only access ends.
    api.db.contracts.find((c) => c.id === created.id)!.status = 'Active';
    await api.devLogin(USER.cam);
    expect((await problemOf(api.getContract(created.id))).status).toBe(404);
  });

  it('deletes a draft for its creator, owner or an admin only, and only while it is a draft', async () => {
    const api = as(USER.cam);
    const a = await api.createContract(input({ title: 'Delete me', ownerId: USER.jon }));
    await api.createObligation(a.id, { description: 'Task on the draft', dueDate: null, frequencyMonths: null, responsibleId: USER.jon });
    // Mette (same department, not creator or owner) can see it but may not delete it.
    await api.devLogin(USER.met);
    expect((await api.getContract(a.id)).canDelete).toBe(false);
    expect(await problemOf(api.deleteContract(a.id))).toMatchObject({ status: 403, type: R5_PROBLEMS.notPermitted });
    // The owner may.
    await api.devLogin(USER.jon);
    await api.deleteContract(a.id);
    expect(api.db.contracts.some((c) => c.id === a.id)).toBe(false);
    expect(api.db.obligations.some((o) => o.contractId === a.id)).toBe(false);
    expect((await api.getHome()).tasks.some((t) => t.contractId === a.id)).toBe(false);
    // Not a draft: 409.
    const active = api.db.contracts.find((c) => c.status === 'Active' && c.ownerId === USER.jon)!;
    expect(await problemOf(api.deleteContract(active.id))).toMatchObject({ status: 409, type: R5_PROBLEMS.notDraft });
    // The creator may delete their own draft; the audit log records it.
    await api.devLogin(USER.cam);
    const b = await api.createContract(input({ title: 'Mine to delete', ownerId: USER.jon }));
    await api.deleteContract(b.id);
    await api.devLogin(USER.pet);
    expect((await api.admin.getAudit({ action: ['contract.deleted'] })).items.map((e) => e.text).some((t) => t.includes('Mine to delete'))).toBe(true);
  });
});

describe('shared views (item 8)', () => {
  it('only the creator or an admin can rename or delete a shared view; others see it read-only', async () => {
    const api = as(USER.met);
    const shared = (await api.getViews()).find((v) => v.scope === 'Shared')!;
    expect(shared).toMatchObject({ ownerName: 'Mette Kjær', canEdit: true });
    const body = { name: 'Renamed by someone else', scope: shared.scope, columns: shared.columns, query: shared.query, isDefault: false };

    await api.devLogin(USER.jon);
    const seen = (await api.getViews()).find((v) => v.id === shared.id)!;
    expect(seen).toMatchObject({ ownerName: 'Mette Kjær', canEdit: false });
    const refused = await problemOf(api.deleteView(shared.id));
    expect(refused).toMatchObject({ status: 403, type: R5_PROBLEMS.notPermitted });
    expect(refused.detail).toBe('Only Mette Kjær or an administrator can delete this shared view.');
    expect((await problemOf(api.updateView(shared.id, body))).status).toBe(403);
    expect(api.db.views.find((v) => v.id === shared.id)?.name).toBe(shared.name);

    // The creator renames it; an administrator deletes it.
    await api.devLogin(USER.met);
    expect((await api.updateView(shared.id, { ...body, name: 'Purchasing renewals' })).name).toBe('Purchasing renewals');
    await api.devLogin(USER.pet);
    expect((await api.getViews()).find((v) => v.id === shared.id)?.canEdit).toBe(true);
    await api.deleteView(shared.id);
    expect(api.db.views.some((v) => v.id === shared.id)).toBe(false);
  });

  it("an administrator cannot touch someone else's personal view (it is not visible)", async () => {
    const api = as(USER.pet);
    const personal = api.db.views.find((v) => v.scope === 'Personal' && v.ownerId !== USER.pet)!;
    expect((await problemOf(api.deleteView(personal.id))).status).toBe(404);
  });
});

describe('audit log with from and to (item 9)', () => {
  it('a contract edit carries the changed fields with label, canonical values and type', async () => {
    const api = as(USER.jon);
    const c = await api.createContract(input());
    await api.updateContract(c.id, input({ endDate: '2028-12-31', annualValue: 450_000, autoRenew: true, renewalMonths: 12, ownerId: USER.cam }));
    const detail = await api.getContract(c.id);
    const entry = detail.activity.find((a) => a.action === 'ContractUpdated')!;
    const byField = Object.fromEntries((entry.changes ?? []).map((x) => [x.field, x]));
    expect(byField.endDate).toEqual({ field: 'endDate', label: 'End date', from: '2027-12-31', to: '2028-12-31', type: 'date' });
    expect(byField.annualValue).toEqual({ field: 'annualValue', label: 'Annual value', from: '400000', to: '450000', type: 'money', currency: 'DKK' });
    expect(byField.autoRenew).toMatchObject({ from: 'false', to: 'true', type: 'bool' });
    // People are names, never ids.
    expect(byField.ownerId).toMatchObject({ label: 'Owner', from: 'Jonas Bak', to: 'Camilla Frost', type: 'ref' });
    expect(byField.renewalMonths).toMatchObject({ from: null, to: '12', type: 'number' });

    await api.devLogin(USER.pet);
    const log = await api.admin.getAudit({ contractId: c.id, changesOnly: true });
    expect(log.items).toHaveLength(1);
    expect(log.items[0]).toMatchObject({ userId: USER.jon, who: 'Jonas Bak', contractNo: c.contractNo, area: 'Contract', actionLabel: 'Document updated' });
    expect(log.items[0]?.changes).toEqual(entry.changes);
  });

  it('filters by user, action, field, date range and text', async () => {
    const api = as(USER.jon);
    const c = await api.createContract(input());
    await api.updateContract(c.id, input({ paymentTerms: 'Net 45 days' }));
    await api.devLogin(USER.pet);
    const all = await api.admin.getAudit({});
    expect(all.total).toBeGreaterThan(5);
    expect((await api.admin.getAudit({ userId: USER.jon, contractId: c.id })).items.every((e) => e.userId === USER.jon)).toBe(true);
    const byField = await api.admin.getAudit({ field: 'paymentTerms' });
    expect(byField.items.length).toBeGreaterThan(0);
    expect(byField.items.every((e) => e.changes?.some((x) => x.field === 'paymentTerms'))).toBe(true);
    expect((await api.admin.getAudit({ q: 'net 45 days' })).items.some((e) => e.contractId === c.id)).toBe(true);
    expect((await api.admin.getAudit({ action: ['ContractCreated'], contractId: c.id })).items.map((e) => e.action)).toEqual(['ContractCreated']);
    expect((await api.admin.getAudit({ from: '2026-11-22', to: '2026-11-22', contractId: c.id })).total).toBe(2);
    expect((await api.admin.getAudit({ from: '2026-11-23', contractId: c.id })).total).toBe(0);
    expect((await problemOf(api.admin.getAudit({ from: '22-11-2026' }))).status).toBe(400);
    const facets = await api.admin.getAuditFacets();
    expect(facets.fields.some((f) => f.value === 'paymentTerms' && f.label === 'Payment terms')).toBe(true);
    expect(facets.actions.some((a) => a.value === 'ContractUpdated')).toBe(true);
    expect(facets.users.some((u) => u.name === 'Jonas Bak')).toBe(true);
    expect((await problemOf(as(USER.jon).admin.getAudit({}))).status).toBe(403);
  });

  it('settings changes carry from and to as well (users, reminders, notification templates)', async () => {
    const api = as(USER.pet);
    const jonas = (await api.admin.getUsers()).find((u) => u.id === USER.jon)!;
    await api.admin.updateUser(jonas.id, { name: jonas.name, email: jonas.email, title: jonas.title, roles: ['ContractOwner', 'Approver'], departmentIds: jonas.departmentIds, managedEntityIds: [], isGroupManagement: false, isActive: true, entityId: jonas.entityId, canSendForSignature: jonas.canSendForSignature, signatureEntityIds: jonas.signatureEntityIds });
    await api.admin.updateReminderSettings({ noticeDays: [90, 45], escalationDays: 10, obligationDays: 14 });
    const settings = await api.admin.getNotificationSettings();
    await api.admin.updateNotificationSettings({ ...settings, events: settings.events.map((e) => (e.event === 'Escalation' ? { ...e, subject: 'Escalated: {{contract.title}}' } : e)) });

    const log = (await api.admin.getAudit({ changesOnly: true })).items;
    const user = log.find((e) => e.subject === 'User: Jonas Bak')!;
    expect(user.changes).toEqual([{ field: 'roles', label: 'Roles', from: 'ContractOwner', to: 'ContractOwner; Approver', type: 'list' }]);
    const reminders = log.find((e) => e.subject === 'Reminder settings')!;
    expect(reminders.changes).toEqual(expect.arrayContaining([
      { field: 'noticeDays', label: 'Reminder days', from: '120; 60; 30', to: '90; 45', type: 'list' },
      { field: 'escalationDays', label: 'Escalation days', from: '14', to: '10', type: 'number' },
    ]));
    const notif = log.find((e) => e.subject === 'Notification settings')!;
    expect(notif.changes).toEqual([expect.objectContaining({ field: 'events.Escalation.subject', from: 'Escalation: no decision on {{contract.title}}', to: 'Escalated: {{contract.title}}' })]);
  });

  it('exports CSV with one row per change, including from and to', async () => {
    const api = as(USER.jon);
    const c = await api.createContract(input());
    await api.updateContract(c.id, input({ endDate: '2028-12-31', paymentTerms: 'Net 45 days' }));
    await api.devLogin(USER.pet);
    const file = await api.admin.exportAudit({ contractId: c.id });
    expect(file.fileName).toBe('audit-log-2026-11-22.csv');
    const lines = (await file.blob.text()).replace('\ufeff', '').trim().split('\r\n');
    expect(lines[0]).toBe('"When";"User";"Area";"Action";"Document no";"Document";"Subject";"Field";"From";"To";"Text"');
    expect(lines).toHaveLength(4);
    expect(lines.some((l) => l.includes('"End date";"2027-12-31";"2028-12-31"'))).toBe(true);
    expect(lines.some((l) => l.includes('"Payment terms";"";"Net 45 days"'))).toBe(true);
  });
});

describe('e-mail as HTML and the outbox (item 10)', () => {
  it('lists one row per message, newest first, with filters and paging', async () => {
    const api = as(USER.pet);
    const page = await api.admin.getOutboxMessages({});
    expect(page.total).toBeGreaterThanOrEqual(5);
    expect(page.items[0]).toMatchObject({ channel: 'Email', recipientName: 'Peter Aagaard', event: 'SyncFailed', status: 'Stored' });
    expect([...page.items].sort((a, b) => b.createdAt.localeCompare(a.createdAt))).toEqual(page.items);
    expect((await api.admin.getOutboxMessages({ status: 'Failed' })).items.map((m) => m.recipientName)).toEqual(['Thomas Riis']);
    expect((await api.admin.getOutboxMessages({ recipient: 'mette' })).items.every((m) => m.recipientName === 'Mette Kjær')).toBe(true);
    expect((await api.admin.getOutboxMessages({ event: 'ApprovalRequested' })).items.every((m) => m.event === 'ApprovalRequested')).toBe(true);
    expect((await api.admin.getOutboxMessages({ q: 'escalation' })).total).toBe(1);
    expect((await api.admin.getOutboxMessages({ from: '2026-11-21' })).total).toBe(1);
    expect((await api.admin.getOutboxMessages({ pageSize: 2, page: 2 })).items).toHaveLength(2);
    expect((await problemOf(as(USER.jon).admin.getOutboxMessages({}))).status).toBe(403);
  });

  it('returns the stored HTML, the plain text and the headers of one message; the HTML has no script and no remote content', async () => {
    const api = as(USER.pet);
    const failed = (await api.admin.getOutboxMessages({ status: 'Failed' })).items[0]!;
    const m = await api.admin.getOutboxMessage(failed.id);
    expect(m.html).toMatch(/^<!doctype html>/);
    expect(m.html).toContain(failed.subject.replace('–', '–'));
    expect(m.html).not.toMatch(/<script|javascript:|onerror=|<link|src="http/i);
    expect(m.text).toContain(failed.subject);
    expect(m.text).not.toContain('<');
    expect(m.headers).toMatchObject({ to: 'Thomas Riis <thomas.riis@dafa.example>', status: 'Failed', sentAt: null });
    expect(m.headers.error).toMatch(/rejected/);
    // The stored copy does not change when the message is read again.
    expect((await api.admin.getOutboxMessage(failed.id)).html).toBe(m.html);
    expect((await problemOf(api.admin.getOutboxMessage('nope'))).status).toBe(404);
  });

  it('values in a message are HTML-encoded, so markup in a title cannot become markup in the e-mail', async () => {
    const api = as(USER.pet);
    api.db.outbox.push({ id: 'x1', createdAt: '2026-11-22T10:00:00Z', toUserId: USER.jon, subject: 'Hello <img src=x onerror=alert(1)>', body: '<script>alert(1)</script>', channel: 'Mail', contractId: null });
    const m = await api.admin.getOutboxMessage('x1');
    expect(m.html).not.toContain('<script>alert');
    expect(m.html).not.toContain('<img src=x');
    expect(m.html).toContain('&lt;script&gt;alert(1)&lt;/script&gt;');
  });

  it('resend makes a new row with the same content; an inactive recipient is refused', async () => {
    const api = as(USER.pet);
    const before = await api.admin.getOutboxMessages({});
    const original = before.items.find((m) => m.status === 'Failed')!;
    const copy = await api.admin.resendOutboxMessage(original.id);
    expect(copy).toMatchObject({ subject: original.subject, recipientName: original.recipientName, resentFromId: original.id });
    expect(copy.id).not.toBe(original.id);
    expect((await api.admin.getOutboxMessages({})).total).toBe(before.total + 1);
    expect((await api.admin.getOutboxMessage(copy.id)).html).toBe((await api.admin.getOutboxMessage(original.id)).html);
    api.db.users.find((u) => u.id === USER.tho)!.isActive = false;
    expect(await problemOf(api.admin.resendOutboxMessage(original.id))).toMatchObject({ status: 409, detail: 'Thomas Riis is no longer active.' });
  });

  it('the template preview returns the branded HTML and the plain text', async () => {
    const api = as(USER.pet);
    const p = await api.admin.previewNotificationTemplate({ event: 'NoticeReminder', subject: 'Reminder: {{contract.title}}', body: 'Hi {{recipient.name}},\n\nDeadline {{deadline}}. {{nope}}' });
    expect(p.unknown).toEqual(['nope']);
    expect(p.html).toContain('Reminder: Raw material supply – rubber compounds');
    expect(p.html).toContain('Open in DAFADocs');
    expect(p.html).toContain('Change your notification settings');
    expect(p.text).toContain('Hi Mette Kjær,');
  });
});

describe('Teams is not used (item 1)', () => {
  it('settings and preferences never return Teams, and a Teams channel sent in is dropped', async () => {
    const api = as(USER.pet);
    const s = await api.admin.getNotificationSettings();
    expect(s.events.flatMap((e) => e.channels)).not.toContain('Teams');
    expect(s.events.find((e) => e.event === 'ObligationDue')?.label).toBe('Task or obligation due');
    const saved = await api.admin.updateNotificationSettings({ ...s, events: s.events.map((e) => ({ ...e, channels: [...e.channels, 'Teams' as const] })) });
    expect(saved.events.flatMap((e) => e.channels)).not.toContain('Teams');
    const prefs = await api.getPreferences();
    expect(prefs.events.every((e) => e.teams === false)).toBe(true);
    const back = await api.updatePreferences({ ...prefs, events: prefs.events.map((e) => ({ ...e, teams: true, email: true, inApp: true })) });
    expect(back.events.every((e) => e.teams === false)).toBe(true);
    // A channel the administrator has not turned on stays off and is reported as not allowed.
    const watched = back.events.find((e) => e.event === 'WatchedContractChanged')!;
    expect(watched).toMatchObject({ emailAllowed: false, email: false, inAppAllowed: true, inApp: true });
  });
});

describe('My settings lists only the events the user can receive', () => {
  const eventsOf = async (user: string, api: ReturnType<typeof as>) => {
    await api.devLogin(user);
    return (await api.getPreferences()).events.map((e) => e.event);
  };

  it('hides administrator-only events from other users and keeps their stored choice', async () => {
    const api = as(USER.pet);
    expect(await eventsOf(USER.pet, api)).toEqual(expect.arrayContaining(['ImportFinished', 'SyncFailed', 'Escalation']));
    const before = await eventsOf(USER.jon, api);
    expect(before).toContain('Escalation');
    expect(before).not.toContain('ImportFinished');
    expect(before).not.toContain('SyncFailed');

    const configure = async (extraRecipientIds: string[]) => {
      await api.devLogin(USER.pet);
      const s = await api.admin.getNotificationSettings();
      await api.admin.updateNotificationSettings({ ...s, events: s.events.map((e) => (e.event === 'Escalation' ? { ...e, recipients: ['Admins' as const], extraRecipientIds } : e)) });
    };
    await api.devLogin(USER.jon);
    const prefs = await api.getPreferences();
    await api.updatePreferences({ ...prefs, events: prefs.events.map((e) => (e.event === 'Escalation' ? { ...e, email: false } : e)) });
    await configure([]);
    expect(await eventsOf(USER.jon, api)).not.toContain('Escalation');
    await api.updatePreferences(await api.getPreferences());
    await configure([USER.jon]);
    await api.devLogin(USER.jon);
    expect((await api.getPreferences()).events.find((e) => e.event === 'Escalation')).toMatchObject({ email: false, inApp: true });
  });
});

describe('template form fields (item 11)', () => {
  it('returns the catalog for any signed-in user, with the active custom fields', async () => {
    const api = as(USER.emm);
    const catalog = await api.getTemplateFields();
    expect(catalog.groups.map((g) => g.key)).toContain('Custom');
    const custom = catalog.fields.filter((f) => f.group === 'Custom');
    const active = api.db.customFields.filter((d) => d.isActive);
    expect(custom.map((f) => f.key)).toEqual(active.map((d) => `custom.${d.key}`));
    expect(catalog.fields.find((f) => f.key === 'contract.title')).toMatchObject({ placeholder: '{{contract.title}}', label: 'Title', type: 'Text' });
    // Deactivating a custom field takes it out of the list.
    active[0]!.isActive = false;
    expect((await api.getTemplateFields()).fields.some((f) => f.key === `custom.${active[0]!.key}`)).toBe(false);
  });
});
