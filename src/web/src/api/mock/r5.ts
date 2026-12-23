// Release 5 endpoints of the mock API (docs/CONTRACT_V5.md): vacation cover, drafts, audit log
// with from/to, HTML e-mail and outbox, template form fields; Teams is dropped. `decorate` wraps
// the finished mock (after release 4) so the earlier code stays as it was.
import { approverRoleState, BUILT_IN_ROLE_ID } from './approverRoles';
import type { Api } from '../api';
import type {
  AuditArea,
  AuditChange,
  AuditEvent,
  AuditFacets,
  AuditQuery,
  AuditValueType,
  Cover,
  CoverInput,
  Id,
  NotificationSettings,
  OutboxDetail,
  OutboxItem,
  OutboxStatus,
  TeamCover,
  UserPreferences,
} from '../types';
import { auditCsvBlob } from '../../lib/audit';
import { canApprove, canManageCoverFor, coverCycle, coverState, validateCover, type CoverManager } from '../../lib/cover';
import { newId, type AuditRec, type HolidayCoverRec, type OutboxRec, type UserRec } from './db';
import { renderEmailHtml, renderEmailText } from './emailHtml';
import { forbidden, invalidFields, notFound, problem, conflict } from './problems';
import type { MockCtx } from './r3';
import { EVENT_DEFS } from './seedR3';
import { USER } from './seed';
import { buildTemplateFields } from './templateFields';

const NOT_PERMITTED = 'urn:dafa:problem:not-permitted';
const COVER_OVERLAP = 'urn:dafa:problem:cover-overlap';

// ----- audit helpers -----

const FIELD_LABELS: Record<string, string> = {
  title: 'Title', counterpartyName: 'Counterparty', typeId: 'Contract type', entityId: 'Legal entity', departmentId: 'Department', ownerId: 'Owner',
  delegateId: 'Delegate', responsibleId: 'Responsible', startDate: 'Start date', endDate: 'End date', noticePeriodDays: 'Notice period (days)',
  autoRenew: 'Automatic renewal', renewalMonths: 'Renewal period (months)', annualValue: 'Annual value', totalValue: 'Total value', currency: 'Currency',
  paymentTerms: 'Payment terms', priceAdjustment: 'Price adjustment', priceAdjustmentDate: 'Next price adjustment', governingLaw: 'Governing law',
  liabilityCap: 'Liability cap', liabilityCapMonths: 'Liability cap (months of fees)', exclusivity: 'Exclusivity', changeOfControl: 'Change of control', status: 'Status', signedDate: 'Signed date',
  userId: 'Person away', deputyId: 'Deputy', from: 'From', to: 'To', note: 'Note', roles: 'Roles', departmentIds: 'Departments', managedEntityIds: 'Manages entities',
  isActive: 'Active', isGroupManagement: 'Group management', canSendForSignature: 'Can send for signature', signatureEntityIds: 'Signing entities',
  name: 'Name', email: 'E-mail', noticeDays: 'Reminder days', escalationDays: 'Escalation days', obligationDays: 'Task reminder days',
  dateFormat: 'Date format', numberFormat: 'Number format', sessionTimeoutMinutes: 'Session timeout (minutes)', appName: 'App name',
  renewalDecision: 'Renewal decision', approver: 'Approver', tags: 'Tags',
};
const DATE_FIELDS = /(^|\.)(startDate|endDate|signedDate|priceAdjustmentDate|from|to|dueDate)$/;
const MONEY_FIELDS = /(^|\.)(annualValue|totalValue|minValue|maxValue)$/;
const NUMBER_FIELDS = /(^|\.)(noticePeriodDays|renewalMonths|liabilityCapMonths|escalationDays|obligationDays|sessionTimeoutMinutes|expiryDays|rateToDkk|priority|order|frequencyMonths|ddThresholdDkk)$/;
const REF_FIELDS = /(Id|Ids)$|^(owner|delegate|responsible|approver|counterpartyName)$/;

const humanize = (key: string) =>
  key
    .split('.')
    .map((part) => part.replace(/Ids?$/, '').replace(/([a-z0-9])([A-Z])/g, '$1 $2').replace(/^./, (c) => c.toUpperCase()).replace(/ ([A-Z])(?=[a-z])/g, (_m, c: string) => ` ${c.toLowerCase()}`))
    .join(': ');

export function labelOfField(field: string): string {
  return FIELD_LABELS[field] ?? FIELD_LABELS[field.split('.').pop() ?? ''] ?? humanize(field);
}
export function typeOfField(field: string, sample?: string | null): AuditValueType {
  if (DATE_FIELDS.test(field)) return 'date';
  if (MONEY_FIELDS.test(field)) return 'money';
  if (NUMBER_FIELDS.test(field)) return 'number';
  if (sample === 'true' || sample === 'false' || sample === 'Yes' || sample === 'No') return 'bool';
  if (REF_FIELDS.test(field)) return 'ref';
  return 'text';
}
const boolText = (v: string | null) => (v === 'Yes' ? 'true' : v === 'No' ? 'false' : v);

const ACTION_LABELS: Record<string, string> = {
  ContractCreated: 'Document created', ContractUpdated: 'Document updated', ContractSubmitted: 'Sent for approval', ContractSigned: 'Document signed',
  RenewalDecision: 'Renewal decision', DocumentUploaded: 'Document uploaded', DocumentOpened: 'Document opened', ApprovalDecision: 'Approval decision',
  ApprovalDelegated: 'Approval delegated', ReminderSent: 'Reminder sent', SettingsChanged: 'Settings changed', RegisterExported: 'Register exported',
  JobsRun: 'Jobs run', ObligationCreated: 'Task or obligation added', ObligationUpdated: 'Task or obligation changed', ObligationCompleted: 'Task or obligation done',
  ObligationDeleted: 'Task or obligation deleted', 'cover.created': 'Cover set', 'cover.updated': 'Cover changed', 'cover.deleted': 'Cover cancelled',
  'contract.deleted': 'Draft deleted', 'outbox.resent': 'Message resent', 'user.updated': 'User changed', 'user.created': 'User created',
  'contract.reassigned': 'Document reassigned', 'contract.bulk': 'Bulk change', 'view.created': 'Shared view created', 'view.updated': 'Shared view changed', 'view.deleted': 'Shared view deleted',
};
function actionLabel(action: string): string {
  if (ACTION_LABELS[action]) return ACTION_LABELS[action] as string;
  const spaced = action.replace(/[._-]/g, ' ').replace(/([a-z])([A-Z])/g, '$1 $2').toLowerCase();
  return spaced.charAt(0).toUpperCase() + spaced.slice(1);
}
function areaOf(action: string): AuditArea {
  const a = action.toLowerCase();
  if (a.startsWith('approval')) return 'Approval';
  if (a.startsWith('document')) return 'Document';
  if (a.startsWith('signature')) return 'Signature';
  if (a.startsWith('user') || a.startsWith('cover') || a.includes('reassign')) return 'Users';
  if (a.startsWith('settings') || a.startsWith('view') || a.startsWith('template')) return 'Settings';
  if (a.startsWith('counterparty') || a.startsWith('entity') || a.startsWith('department') || a.startsWith('tag') || a.startsWith('currenc')) return 'MasterData';
  if (a.startsWith('import') || a.startsWith('sync')) return 'Import';
  if (a.startsWith('job') || a.startsWith('reminder') || a.startsWith('register') || a.startsWith('outbox') || a.startsWith('storage')) return 'System';
  return 'Contract';
}

/** Keys that are not settings a person changed (ids, timestamps, derived values). */
const SKIP = new Set(['id', 'updatedAt', 'createdAt', 'contractCount', 'templateCount', 'lastSignInAt', 'placeholders', 'label', 'link', 'version', 'nextRunAt', 'lastRun', 'source', 'syncedFields', 'checkedAt', 'runs', 'externalId', 'initials', 'ownerName', 'canEdit']);

function flatten(value: unknown, prefix: string, out: Record<string, unknown>): void {
  if (Array.isArray(value)) {
    if (value.every((x) => x === null || typeof x !== 'object')) {
      out[prefix] = value;
      return;
    }
    value.forEach((el, i) => {
      const o = el as Record<string, unknown>;
      const key = o.event ?? o.code ?? o.key ?? o.entityId ?? o.typeId ?? o.id ?? i;
      flatten(el, `${prefix}.${String(key)}`, out);
    });
    return;
  }
  if (value && typeof value === 'object') {
    for (const [k, v] of Object.entries(value)) if (!SKIP.has(k)) flatten(v, prefix ? `${prefix}.${k}` : k, out);
    return;
  }
  out[prefix] = value;
}

export interface R5State {
  seeded: boolean;
}

export function createR5(ctx: MockCtx) {
  const { db, run } = ctx;
  const isAdmin = (u: UserRec) => u.roles.includes('Admin');
  const homeEntity = (id: Id): Id | null => db.r4?.users[id]?.entityId ?? null;
  // December 2026: holders of the Department head approver role count as heads too.
  const headOf = (u: UserRec): Id[] => [
    ...new Set([
      ...Object.entries(db.departmentHeads).filter(([, uid]) => uid === u.id).map(([d]) => d),
      ...approverRoleState(db).holders.filter((h) => h.roleId === BUILT_IN_ROLE_ID.DepartmentHead && h.userId === u.id && h.scopeId).map((h) => h.scopeId as Id),
    ]),
  ];
  const manager = (u: UserRec): CoverManager => ({ id: u.id, roles: u.roles, headOfDepartmentIds: headOf(u), managedEntityIds: u.managedEntityIds });
  const person = (u: UserRec) => ({ id: u.id, name: u.name, isActive: u.isActive, roles: u.roles, departmentIds: u.departmentIds, entityId: homeEntity(u.id) });
  const canManage = (u: UserRec, targetId: Id): boolean => {
    const t = ctx.userOf(targetId);
    return !!t && canManageCoverFor(manager(u), person(t));
  };
  const manageable = (u: UserRec) => db.users.filter((x) => x.isActive && x.id !== u.id && canManage(u, x.id));
  /** As the API: holds a function that covers other people (administrator, department head, entity manager); not whether anyone falls under it. */
  const managesOthers = (u: UserRec): boolean => isAdmin(u) || headOf(u).length > 0 || u.managedEntityIds.length > 0;
  /**
   * As the API: a cover the caller neither manages nor is the deputy of is reported as missing
   * (404), so its existence is not revealed; the deputy sees it but may not change it (403).
   */
  const editableCover = (id: Id, u: UserRec, verb: string): HolidayCoverRec => {
    const rec = db.holidayCover.find((h) => h.id === id);
    if (!rec || (!canManage(u, rec.userId) && rec.deputyId !== u.id)) throw notFound('Cover');
    if (!canManage(u, rec.userId)) throw problem(403, 'Forbidden', `You can only ${verb} cover for yourself or for people in your own department.`, undefined, NOT_PERMITTED);
    return rec;
  };

  /** Resolves ids in audit values to names, so the log never shows a GUID. */
  const refName = (v: unknown): string | null => {
    if (v === null || v === undefined || v === '') return null;
    if (typeof v !== 'string') return String(v);
    if (!/^[0-9a-f]{8}-[0-9a-f]{4}-/i.test(v)) return v;
    const hit = [db.users, db.entities, db.departments, db.contractTypes, db.tags, db.suppliers].map((l) => (l as { id: Id; name: string }[]).find((x) => x.id === v)).find(Boolean);
    return hit?.name ?? v;
  };
  const displayOf = (v: unknown): string | null => {
    if (Array.isArray(v)) return v.length ? v.map((x) => refName(x) ?? '').join('; ') : null;
    if (typeof v === 'boolean') return String(v);
    return refName(v);
  };
  function diff(before: unknown, after: unknown): NonNullable<AuditRec['changes']> {
    const a: Record<string, unknown> = {};
    const b: Record<string, unknown> = {};
    flatten(before, '', a);
    flatten(after, '', b);
    const changes: NonNullable<AuditRec['changes']> = [];
    for (const key of new Set([...Object.keys(a), ...Object.keys(b)])) {
      if (JSON.stringify(a[key] ?? null) === JSON.stringify(b[key] ?? null)) continue;
      const from = displayOf(a[key]);
      const to = displayOf(b[key]);
      if (from === to) continue;
      const sample = b[key] ?? a[key];
      const type: AuditValueType = Array.isArray(sample) ? 'list' : typeof sample === 'boolean' ? 'bool' : typeof sample === 'number' ? (MONEY_FIELDS.test(key) ? 'money' : 'number') : typeOfField(key);
      const secret = /secret|password|apikey|token/i.test(key);
      changes.push({ field: key, label: labelOfField(key), from: secret ? '••••' : from, to: secret ? '••••' : to, type: secret ? 'text' : type });
    }
    return changes;
  }

  function toChanges(rec: AuditRec): AuditChange[] {
    const contract = rec.contractId ? db.contracts.find((c) => c.id === rec.contractId) : undefined;
    return (rec.changes ?? []).map((c) => {
      const type = c.type ?? typeOfField(c.field, c.to ?? c.from);
      const label = c.label ?? (c.field.startsWith('cf.') ? (db.customFields.find((d) => `cf.${d.key}` === c.field)?.label ?? labelOfField(c.field)) : labelOfField(c.field));
      const norm = (v: string | null) => (v === null || v === '' ? null : type === 'bool' ? boolText(v) : v);
      return { field: c.field, label, from: norm(c.from), to: norm(c.to), type, ...(type === 'money' ? { currency: c.currency ?? contract?.currency ?? null } : {}) };
    });
  }
  function toAuditEvent(rec: AuditRec): AuditEvent {
    const c = rec.contractId ? db.contracts.find((x) => x.id === rec.contractId) : undefined;
    return {
      id: rec.id,
      at: rec.at,
      who: ctx.userName(rec.userId),
      userId: rec.userId,
      action: rec.action,
      actionLabel: actionLabel(rec.action),
      area: areaOf(rec.action),
      contractId: rec.contractId,
      contractNo: c?.contractNo ?? null,
      contractTitle: c?.title ?? null,
      subject: rec.subject ?? null,
      text: rec.text,
      changes: toChanges(rec),
    };
  }
  function filterAudit(query: AuditQuery): AuditEvent[] {
    const actions = query.action ?? [];
    const areas = query.area ?? [];
    const q = query.q?.trim().toLowerCase();
    for (const k of ['from', 'to'] as const) {
      const v = query[k];
      if (v && !/^\d{4}-\d{2}-\d{2}$/.test(v)) throw invalidFields({ [k]: ['Enter a date as yyyy-MM-dd'] });
    }
    return db.audit
      .filter((a) => !query.contractId || a.contractId === query.contractId)
      .filter((a) => !query.userId || a.userId === query.userId)
      .filter((a) => actions.length === 0 || actions.includes(a.action))
      .filter((a) => !query.from || a.at.slice(0, 10) >= query.from)
      .filter((a) => !query.to || a.at.slice(0, 10) <= query.to)
      .sort((a, b) => b.at.localeCompare(a.at))
      .map(toAuditEvent)
      .filter((e) => areas.length === 0 || (e.area && areas.includes(e.area)))
      .filter((e) => !query.field || e.changes?.some((c) => c.field === query.field))
      .filter((e) => !query.changesOnly || (e.changes?.length ?? 0) > 0)
      .filter((e) => !q || [e.text, e.subject, e.contractNo, e.contractTitle, e.who, ...(e.changes ?? []).flatMap((c) => [c.label, c.from, c.to])].some((v) => v?.toLowerCase().includes(q)));
  }

  // ----- cover -----
  function toCover(h: HolidayCoverRec, viewer: UserRec): Cover {
    const deputy = ctx.userOf(h.deputyId);
    return {
      id: h.id,
      userId: h.userId,
      userName: ctx.userName(h.userId),
      deputyId: h.deputyId,
      deputyName: ctx.userName(h.deputyId),
      from: h.from,
      to: h.to,
      note: h.note ?? null,
      state: coverState(h, ctx.today()),
      deputyCanApprove: canApprove(deputy),
      deputyIsActive: deputy?.isActive !== false,
      createdById: h.createdById ?? null,
      createdByName: h.createdById ? ctx.userName(h.createdById) : null,
      createdAt: h.createdAt ?? null,
      canEdit: canManage(viewer, h.userId),
    };
  }
  function checkCover(input: CoverInput, u: UserRec, existing?: HolidayCoverRec): void {
    if (existing && input.userId !== existing.userId) throw invalidFields({ userId: ['The person cannot be changed. Cancel this cover and set a new one.'] });
    const target = ctx.userOf(input.userId);
    if (!target) throw invalidFields({ userId: ['Choose an active user'] });
    if (!canManage(u, input.userId)) throw problem(403, 'Forbidden', 'You can only set cover for yourself or for people in your own department.', undefined, NOT_PERMITTED);
    const check = validateCover(
      { userId: input.userId, deputyId: input.deputyId, from: input.from, to: input.to, note: input.note },
      { users: db.users.map(person), existing: db.holidayCover, today: ctx.today(), editingId: existing?.id, original: existing },
    );
    if (check.overlap) {
      const e = problem(409, 'Conflict', `${target.name} already has cover from ${check.overlap.from} to ${check.overlap.to}.`, undefined, COVER_OVERLAP);
      (e.problem as unknown as Record<string, unknown>).existingId = check.overlap.id;
      throw e;
    }
    const errors = Object.fromEntries(Object.entries(check.errors).map(([k, v]) => [k, [v as string]]));
    if (Object.keys(errors).length) throw invalidFields(errors);
    // As the API: a deputy chain that leads back to the person in the same period is refused.
    const loop = coverCycle({ userId: input.userId, deputyId: input.deputyId, from: input.from, to: input.to }, db.holidayCover.filter((h) => h.id !== existing?.id));
    if (loop) {
      const name = ctx.userName(input.userId);
      throw invalidFields({ deputyId: [`${ctx.userName(loop)} is away in that period with ${name} as deputy (directly or through others). Choose a deputy who does not lead back to ${name}`] });
    }
  }
  const coverTerms = (h: Pick<HolidayCoverRec, 'userId' | 'deputyId' | 'from' | 'to' | 'note'>) => ({ userId: h.userId, deputyId: h.deputyId, from: h.from, to: h.to, note: h.note ?? null });
  const coverSubject = (h: Pick<HolidayCoverRec, 'userId'>) => `Cover: ${ctx.userName(h.userId)}`;

  // ----- outbox -----
  const appName = () => db.appSettings.appName;
  const origin = () => (typeof location !== 'undefined' && location.origin && location.origin !== 'null' ? location.origin : 'https://contracts.dafa.example');
  function renderFor(m: OutboxRec): { html: string; text: string } {
    const to = ctx.userOf(m.toUserId);
    const c = m.contractId ? db.contracts.find((x) => x.id === m.contractId) : undefined;
    const facts: [string, string][] = c
      ? [
          ['Contract', `${c.contractNo} · ${c.title}`],
          ['Counterparty', c.counterpartyName],
          ...(ctx.deadlineOf(c) ? ([['Notice deadline', ctx.deadlineOf(c) as string]] as [string, string][]) : []),
        ]
      : [];
    const parts = {
      appName: appName(),
      logo: db.r4?.branding.full ?? null,
      subject: m.subject,
      body: to ? `Hi ${to.name.split(' ')[0]},\n\n${m.body}` : m.body,
      recipientName: to?.name ?? '',
      contractUrl: c ? `${origin()}/contracts/${c.id}` : null,
      facts,
      reason: `You receive this e-mail because of your role in ${appName()}.`,
      settingsUrl: `${origin()}/preferences`,
    };
    return { html: renderEmailHtml(parts), text: renderEmailText(parts) };
  }
  function stored(m: OutboxRec): { html: string; text: string } {
    // Rendered once and kept: the stored copy is what the recipient received.
    if (!m.html || !m.text) Object.assign(m, renderFor(m));
    return { html: m.html as string, text: m.text as string };
  }
  function toOutboxItem(m: OutboxRec): OutboxItem {
    const to = ctx.userOf(m.toUserId);
    const def = EVENT_DEFS.find((d) => d.event === m.event);
    const status: OutboxStatus = m.status ?? 'Stored';
    return {
      id: m.id,
      createdAt: m.createdAt,
      sentAt: status === 'Sent' ? (m.sentAt ?? m.createdAt) : null,
      recipientId: to?.id ?? null,
      // As the API: an empty name when the recipient is not a user (the UI shows the address).
      recipientName: to?.name ?? '',
      recipientEmail: to?.email ?? '',
      subject: m.subject,
      event: m.event ?? 'Other',
      eventLabel: m.event === 'ObligationDue' ? 'Task or obligation due' : (def?.label ?? 'Other'),
      status,
      error: m.error ?? null,
      channel: 'Email',
      contractId: m.contractId,
      contractNo: m.contractId ? (db.contracts.find((c) => c.id === m.contractId)?.contractNo ?? null) : null,
      resentFromId: m.resentFromId ?? null,
    };
  }
  /** A few stored messages so the demo outbox is not empty before the jobs have run. */
  function seedOutbox(): void {
    if (db.r5?.seeded) return;
    db.r5 = { seeded: true };
    const t = ctx.today();
    const at = (daysAgo: number, time: string) => {
      const d = new Date(`${t}T00:00:00Z`);
      d.setUTCDate(d.getUTCDate() - daysAgo);
      return `${d.toISOString().slice(0, 10)}T${time}:00Z`;
    };
    const active = db.contracts.filter((c) => c.status === 'Active');
    const pick = (i: number) => active[i % Math.max(1, active.length)];
    const rows: Partial<OutboxRec>[] = [
      { toUserId: USER.met, event: 'NoticeReminder', subject: `Reminder: ${pick(0)?.title ?? 'Supply agreement'} – notice in 60 days`, body: 'The notice deadline is getting closer. Record a renewal decision in the app: renew, renegotiate, give notice or let it expire.', contractId: pick(0)?.id ?? null, createdAt: at(6, '07:00'), status: 'Sent' },
      { toUserId: USER.ras, event: 'ApprovalRequested', subject: `Approval needed: ${pick(1)?.title ?? 'Framework agreement'}`, body: 'Mette Kjær asks for your approval as Group CFO.', contractId: pick(1)?.id ?? null, createdAt: at(4, '10:24'), status: 'Sent' },
      { toUserId: USER.jon, event: 'ObligationDue', subject: 'Task or obligation due: annual price review', body: 'A task on the contract is due in 14 days. Mark it as done in the app when it is handled.', contractId: pick(2)?.id ?? null, createdAt: at(3, '07:00'), status: 'Sent' },
      { toUserId: USER.tho, event: 'Escalation', subject: `Escalation: no decision on ${pick(3)?.title ?? 'Logistics agreement'}`, body: 'No renewal decision has been recorded 14 days before the notice deadline.', contractId: pick(3)?.id ?? null, createdAt: at(2, '07:00'), status: 'Failed', error: 'Mailbox unavailable (550 5.1.1). The address was rejected by the mail server.' },
      { toUserId: USER.pet, event: 'SyncFailed', subject: 'Sync failed: ERP vendors (Power BI)', body: 'The last run of ERP vendors (Power BI) failed. Open Settings to see the errors.', contractId: null, createdAt: at(1, '02:15'), status: 'Stored' },
    ];
    for (const r of rows) db.outbox.push({ id: newId(), channel: 'Mail', ...r } as OutboxRec);
  }
  seedOutbox();

  const stripTeams = (s: NotificationSettings): NotificationSettings => ({
    ...s,
    events: s.events.map((e) => ({ ...e, label: e.event === 'ObligationDue' ? 'Task or obligation due' : e.label, channels: e.channels.filter((c) => c !== 'Teams') })),
  });
  const prefs = (p: UserPreferences): UserPreferences => ({
    ...p,
    events: p.events.map((e) => {
      const s = db.notificationSettings.events.find((x) => x.event === e.event);
      const emailAllowed = !!s?.enabled && s.channels.includes('Email');
      const inAppAllowed = !!s?.enabled && s.channels.includes('InApp');
      return { ...e, label: e.event === 'ObligationDue' ? 'Task or obligation due' : e.label, teams: false, email: e.email && emailAllowed, inApp: e.inApp && inAppAllowed, emailAllowed, inAppAllowed };
    }),
  });

  const top: Pick<Api, 'getCover' | 'getTeamCover' | 'createCover' | 'updateCover' | 'deleteCover' | 'deleteContract' | 'getTemplateFields'> = {
    getCover: (query = {}) =>
      run(() => {
        const u = ctx.me();
        const scope = query.scope ?? 'mine';
        if (scope === 'all' && !isAdmin(u)) throw forbidden('Only administrators can see every cover.');
        return db.holidayCover
          .filter((h) => (scope === 'all' ? true : scope === 'team' ? canManage(u, h.userId) : h.userId === u.id || h.deputyId === u.id))
          .map((h) => toCover(h, u))
          .filter((c) => query.includePast || c.state !== 'Past')
          .sort((a, b) => a.from.localeCompare(b.from) || a.userName.localeCompare(b.userName));
      }),
    getTeamCover: () =>
      run((): TeamCover => {
        const u = ctx.me();
        const people = manageable(u);
        if (!managesOthers(u)) throw problem(403, 'Forbidden', 'Team cover is for department heads, entity managers and administrators.', undefined, NOT_PERMITTED);
        return {
          departments: headOf(u).map((id) => ({ id, name: ctx.nameOf(db.departments, id) })),
          entities: u.managedEntityIds.map((id) => ({ id, name: ctx.nameOf(db.entities, id) })),
          all: isAdmin(u),
          people: people
            .sort((a, b) => a.name.localeCompare(b.name))
            .map((p) => ({
              userId: p.id,
              name: p.name,
              initials: p.initials,
              email: p.email,
              title: p.title.split(' · ')[0] || null,
              departmentIds: [...p.departmentIds],
              departmentNames: p.departmentIds.map((id) => ctx.nameOf(db.departments, id)),
              entityName: homeEntity(p.id) ? ctx.nameOf(db.entities, homeEntity(p.id)) : null,
              isApprover: canApprove(p),
              covers: db.holidayCover
                .filter((h) => h.userId === p.id)
                .map((h) => toCover(h, u))
                .filter((c) => c.state !== 'Past')
                .sort((a, b) => a.from.localeCompare(b.from)),
            })),
        };
      }),
    createCover: (input) =>
      run(() => {
        const u = ctx.me();
        checkCover(input, u);
        const rec: HolidayCoverRec = { id: newId(), userId: input.userId, deputyId: input.deputyId, from: input.from, to: input.to, note: input.note?.trim() || null, createdById: u.id, createdAt: ctx.now() };
        db.holidayCover.push(rec);
        ctx.audit('cover.created', null, `${ctx.userName(rec.deputyId)} covers for ${ctx.userName(rec.userId)} from ${rec.from} to ${rec.to}`, u.id, ctx.now(), diff({}, coverTerms(rec)));
        (db.audit[db.audit.length - 1] as AuditRec).subject = coverSubject(rec);
        return toCover(rec, u);
      }),
    updateCover: (id, input) =>
      run(() => {
        const u = ctx.me();
        const rec = editableCover(id, u, 'change');
        checkCover(input, u, rec);
        const before = coverTerms(rec);
        Object.assign(rec, { deputyId: input.deputyId, from: input.from, to: input.to, note: input.note?.trim() || null });
        ctx.audit('cover.updated', null, `Cover for ${ctx.userName(rec.userId)} changed`, u.id, ctx.now(), diff(before, coverTerms(rec)));
        (db.audit[db.audit.length - 1] as AuditRec).subject = coverSubject(rec);
        return toCover(rec, u);
      }),
    deleteCover: (id) =>
      run(() => {
        const u = ctx.me();
        const rec = editableCover(id, u, 'cancel');
        db.holidayCover = db.holidayCover.filter((h) => h.id !== id);
        ctx.audit('cover.deleted', null, `Cover for ${ctx.userName(rec.userId)} (${rec.from} to ${rec.to}) cancelled`, u.id, ctx.now(), diff(coverTerms(rec), {}));
        (db.audit[db.audit.length - 1] as AuditRec).subject = coverSubject(rec);
      }),
    deleteContract: (id) =>
      run(() => {
        const u = ctx.me();
        const c = ctx.contractFor(id, u);
        if (!(isAdmin(u) || c.createdBy === u.id || c.ownerId === u.id)) throw problem(403, 'Forbidden', 'Only the person who created the draft, its owner or an administrator can delete it.', undefined, NOT_PERMITTED);
        if (c.status !== 'Draft' || c.approvedAt || c.signedDate) throw problem(409, 'Conflict', 'Only drafts can be deleted.', undefined, 'urn:dafa:problem:not-draft');
        db.contracts = db.contracts.filter((x) => x.id !== id);
        db.obligations = db.obligations.filter((x) => x.contractId !== id);
        db.links = db.links.filter((x) => x.fromId !== id && x.toId !== id);
        db.documents = db.documents.filter((x) => x.contractId !== id);
        db.comments = db.comments.filter((x) => x.contractId !== id);
        db.watchers = db.watchers.filter((x) => x.contractId !== id);
        db.reminders = db.reminders.filter((x) => x.contractId !== id);
        db.approvals = db.approvals.filter((x) => x.contractId !== id);
        for (const k of Object.keys(db.recent)) db.recent[k] = (db.recent[k] ?? []).filter((x) => x !== id);
        for (const a of db.audit) if (a.contractId === id) a.contractId = null;
        ctx.audit('contract.deleted', null, `Draft ${c.contractNo} "${c.title || 'Untitled draft'}" deleted`, u.id);
      }),
    getTemplateFields: () => run(() => (ctx.me(), buildTemplateFields(db.customFields, db.contractTypes, ctx.now()))),
  };

  const admin: Pick<Api['admin'], 'getAuditFacets' | 'exportAudit' | 'getOutboxMessages' | 'getOutboxMessage' | 'resendOutboxMessage'> = {
    getAuditFacets: () =>
      run((): AuditFacets => {
        ctx.admin();
        const events = db.audit.map(toAuditEvent);
        const actions = new Map<string, AuditFacets['actions'][number]>();
        const fields = new Map<string, string>();
        const users = new Map<Id, string>();
        for (const e of events) {
          actions.set(e.action, { value: e.action, label: e.actionLabel ?? e.action, area: e.area ?? 'Contract' });
          for (const c of e.changes ?? []) fields.set(c.field, c.label);
          if (e.userId) users.set(e.userId, e.who);
        }
        return {
          actions: [...actions.values()].sort((a, b) => a.label.localeCompare(b.label)),
          fields: [...fields].map(([value, label]) => ({ value, label })).sort((a, b) => a.label.localeCompare(b.label)),
          users: [...users].map(([id, name]) => ({ id, name })).sort((a, b) => a.name.localeCompare(b.name)),
        };
      }),
    exportAudit: (query = {}) =>
      run(() => {
        ctx.admin();
        const rows = filterAudit(query).slice(0, 50_000);
        return { blob: auditCsvBlob(rows), fileName: `audit-log-${ctx.today()}.csv` };
      }),
    getOutboxMessages: (query = {}) =>
      run(() => {
        ctx.admin();
        const q = query.q?.trim().toLowerCase();
        const r = query.recipient?.trim().toLowerCase();
        const pageSize = Math.min(100, Math.max(1, query.pageSize ?? 25));
        const page = Math.max(1, query.page ?? 1);
        const rows = db.outbox
          .filter((m) => m.channel !== 'Teams')
          .map(toOutboxItem)
          .filter((m) => !q || [m.subject, m.recipientName, m.recipientEmail].some((v) => v.toLowerCase().includes(q)))
          .filter((m) => !r || [m.recipientName, m.recipientEmail].some((v) => v.toLowerCase().includes(r)))
          .filter((m) => !query.event || m.event === query.event)
          .filter((m) => !query.status || m.status === query.status)
          .filter((m) => !query.from || m.createdAt.slice(0, 10) >= query.from)
          .filter((m) => !query.to || m.createdAt.slice(0, 10) <= query.to)
          .sort((a, b) => b.createdAt.localeCompare(a.createdAt));
        return { items: rows.slice((page - 1) * pageSize, page * pageSize), total: rows.length, page, pageSize };
      }),
    getOutboxMessage: (id) =>
      run((): OutboxDetail => {
        ctx.admin();
        const m = db.outbox.find((x) => x.id === id && x.channel !== 'Teams');
        if (!m) throw notFound('Message');
        const item = toOutboxItem(m);
        const { html, text } = stored(m);
        return {
          ...item,
          html,
          text,
          attempts: item.status === 'Failed' ? 3 : 1,
          headers: { from: `${appName()} <no-reply@dafa.example>`, to: `${item.recipientName} <${item.recipientEmail}>`, replyTo: null, messageId: `<${m.id}@contracts.dafa.example>`, sentAt: item.sentAt, status: item.status, error: item.error },
        };
      }),
    resendOutboxMessage: (id) =>
      run(() => {
        const u = ctx.admin();
        const m = db.outbox.find((x) => x.id === id && x.channel !== 'Teams');
        if (!m) throw notFound('Message');
        const to = ctx.userOf(m.toUserId);
        if (to && !to.isActive) throw conflict(`${to.name} is no longer active.`);
        if (!to?.email) throw conflict(`${to?.name ?? 'The recipient'} has no e-mail address.`);
        const { html, text } = stored(m);
        const copy: OutboxRec = { ...m, id: newId(), createdAt: ctx.now(), status: 'Stored', error: null, sentAt: null, resentFromId: m.id, html, text };
        db.outbox.push(copy);
        ctx.audit('outbox.resent', m.contractId, `Message "${m.subject}" resent to ${to.name}`, u.id);
        return toOutboxItem(copy);
      }),
  };

  function decorate<T extends Api>(api: T): T {
    const a = api.admin;
    /** Runs a settings change and records what changed (from -> to) on its audit event. */
    const tracked = <A extends unknown[], R>(action: string, subject: (result: R, ...args: A) => string, before: (...args: A) => Promise<unknown>, fn: (...args: A) => Promise<R>) =>
      async (...args: A): Promise<R> => {
        const prior = await before(...args);
        const start = db.audit.length;
        const result = await fn(...args);
        const changes = diff(prior, result);
        const own = db.audit.slice(start).reverse().find((r) => !r.contractId);
        if (own) Object.assign(own, { changes, subject: subject(result, ...args) });
        else if (changes.length) {
          ctx.audit(action, null, `${subject(result, ...args)} changed`, ctx.me().id, ctx.now(), changes);
          (db.audit[db.audit.length - 1] as AuditRec).subject = subject(result, ...args);
        }
        return result;
      };
    const item = <T2 extends { id: Id }, I>(action: string, kind: string, list: () => Promise<T2[]>, update: (id: Id, input: I) => Promise<T2>, nameOf: (x: T2) => string) =>
      tracked<[Id, I], T2>(action, (r) => `${kind}: ${nameOf(r)}`, async (id) => (await list()).find((x) => x.id === id) ?? {}, update);
    const whole = <I, R>(action: string, subject: string, get: () => Promise<unknown>, fn: (input: I) => Promise<R>) => tracked<[I], R>(action, () => subject, () => get(), fn);
    return {
      ...api,
      getMe: async () => {
        const me = await api.getMe();
        const u = ctx.me();
        return { ...me, headOfDepartmentIds: headOf(u), canManageTeamCover: managesOthers(u) };
      },
      // As the API: `dev/login` answers with the same `Me` as `GET me` (the app uses it as `me`).
      devLogin: async (userId, accessCode) => {
        const me = await api.devLogin(userId, accessCode);
        const u = ctx.me();
        return { ...me, ...(db.r4?.users[u.id] ?? {}), headOfDepartmentIds: headOf(u), canManageTeamCover: managesOthers(u) };
      },
      getPreferences: async () => prefs(await api.getPreferences()),
      updatePreferences: async (input) => prefs(await api.updatePreferences({ ...input, events: input.events.map((e) => ({ ...e, teams: false })) })),
      admin: {
        ...a,
        getAudit: (query = {}) =>
          run(() => {
            ctx.admin();
            const pageSize = Math.min(200, Math.max(1, query.pageSize ?? 50));
            const page = Math.max(1, query.page ?? 1);
            const rows = filterAudit(query);
            return { items: rows.slice((page - 1) * pageSize, page * pageSize), total: rows.length, page, pageSize };
          }),
        getNotificationSettings: async () => stripTeams(await a.getNotificationSettings()),
        updateNotificationSettings: whole('settings.notifications', 'Notification settings', () => a.getNotificationSettings().then(stripTeams), async (input: NotificationSettings) => stripTeams(await a.updateNotificationSettings(stripTeams(input)))),
        previewNotificationTemplate: async (input) => {
          const p = await a.previewNotificationTemplate(input);
          const hasContract = !['ImportFinished', 'SyncFailed'].includes(input.event);
          const parts = {
            appName: appName(),
            logo: db.r4?.branding.full ?? null,
            subject: p.subject,
            body: p.body,
            recipientName: 'Mette Kjær',
            contractUrl: hasContract ? `${origin()}/contracts/…` : null,
            facts: hasContract ? ([['Contract', 'C-2024-0187 · Raw material supply – rubber compounds'], ['Counterparty', 'Nordpolymer Compounds ApS'], ['Notice deadline', '2026-12-15']] as [string, string][]) : [],
            reason: `You receive this e-mail because of your role in ${appName()}.`,
            settingsUrl: `${origin()}/preferences`,
          };
          return { ...p, html: renderEmailHtml(parts), text: renderEmailText(parts) };
        },
        updateUser: item('user.updated', 'User', () => a.getUsers(), a.updateUser, (x) => x.name),
        updateEntity: item('entity.updated', 'Legal entity', () => a.getEntities(), a.updateEntity, (x) => x.name),
        updateTag: item('tag.updated', 'Tag', () => a.getTags(), a.updateTag, (x) => x.name),
        updateApprovalRule: item('settings.approval-rule', 'Approval rule', () => a.getApprovalRules(), a.updateApprovalRule, (x) => x.name),
        updateCustomField: item('settings.custom-field', 'Custom field', () => a.getCustomFields(), a.updateCustomField, (x) => x.label),
        updateTemplateCategory: item('settings.template-categories', 'Template category', () => a.getTemplateCategories(), a.updateTemplateCategory, (x) => x.name),
        updateReminderSettings: whole('settings.reminders', 'Reminder settings', () => a.getReminderSettings(), a.updateReminderSettings),
        updateAppSettings: whole('settings.general', 'General settings', () => a.getAppSettings(), a.updateAppSettings),
        updateESignSettings: whole('settings.esign', 'E-signature settings', () => a.getESignSettings(), a.updateESignSettings),
        updateFieldRules: whole('settings.field-rules', 'Field rules', () => a.getFieldRules(), a.updateFieldRules),
        updateCurrencies: whole('settings.currencies', 'Currencies', () => a.getCurrencies(), a.updateCurrencies),
      },
    };
  }

  return { top, admin, decorate, toChanges, headOf, canManage, diff };
}
