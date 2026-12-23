// Manage > Data control in the mock (December 2026): same comparison, order, checks and task as the API's DataControlService.
import { csvBlob } from '../../lib/csv';
import { addDays } from '../../lib/dates';
import { standardFields } from '../../lib/standard';
import type { ContractListItem, DataControlCheck, DataControlData, DataControlFollowUp, DataControlFollowUpInput, DataControlItem, Id } from '../types';
import { newId, type ContractRec, type Db, type ObligationRec } from './db';
import { conflict, invalid } from './problems';
import { checkDraft, checkWithLimits, shownValues, standardRulesOf } from './standard';

const isOpen = (d: DataControlCheck) => d.result === 'NotStated' || d.result === 'Check';
const recordOf = (db: Db, id: Id): ContractRec => db.contracts.find((c) => c.id === id)!;

/** High counts before any number of Medium, Medium before any number of Low. */
function bySeriousness(a: DataControlItem, b: DataControlItem): number {
  const weight = (i: DataControlItem) => [...(['High', 'Medium', 'Low'] as const).map((s) => i.checks.filter((d) => d.result === 'Outside' && d.severity === s).length), i.checks.filter(isOpen).length];
  const x = weight(a);
  const y = weight(b);
  const at = x.findIndex((n, i) => n !== y[i]);
  return at < 0 ? 0 : (y[at] ?? 0) - (x[at] ?? 0);
}

function checksOf(db: Db, c: ContractRec): DataControlCheck[] {
  const kept = c.status === 'Draft' ? [] : c.deviations.filter((d) => d.result);
  return checkWithLimits(db, { ...c, openEnded: c.endDate === null }).map(({ deviation: d, limits }) => {
    const value = d.value ?? '';
    const then = kept.find((k) => k.field === d.field);
    const same = !then || (then.result === d.result && then.standard === d.standard && (then.value ?? '') === value);
    return {
      field: d.field!,
      result: d.result!,
      severity: d.severity,
      value,
      standard: d.standard,
      reason: (d.result === 'Outside' && c.deviationReasons?.find((r) => r.field === d.field && r.value === value)?.reason) || null,
      ...limits,
      atSubmission: same ? null : { result: then.result!, value: then.value ?? '', standard: then.standard },
    };
  });
}

/** The open follow-up of a document, otherwise the one that was done last. */
export function followUpOf(db: Db, contractId: Id, today: string): DataControlFollowUp | null {
  const tasks = db.obligations.filter((o) => o.fromDataControl && o.contractId === contractId);
  const o = tasks.find((t) => t.status === 'Open') ?? tasks.sort((a, b) => (b.lastCompletedAt ?? '').localeCompare(a.lastCompletedAt ?? ''))[0];
  if (!o) return null;
  const done = o.status === 'Done';
  return {
    id: o.id,
    responsibleName: db.users.find((u) => u.id === o.responsibleId)?.name ?? '',
    dueDate: o.dueDate,
    done,
    overdue: !done && !!o.dueDate && o.dueDate < today,
    doneAt: done ? o.lastCompletedAt : null,
    note: done ? (o.history?.at(-1)?.note ?? null) : null,
  };
}

const ruledFields = (db: Db) => {
  const covered = new Set(standardRulesOf(db).filter((r) => r.isActive).map((r) => r.field));
  return standardFields(db.customFields.filter((f) => f.isActive)).map((f) => ({ ...f, hasRule: covered.has(f.key) }));
};

export function dataControl(db: Db, items: ContractListItem[], today: string): DataControlData {
  return {
    fields: ruledFields(db).filter((f) => f.hasRule).map(({ key, label, unit }) => ({ key, label, unit })),
    items: items
      .map((i): DataControlItem => {
        const c = recordOf(db, i.id);
        const { id, contractNo, title, counterparty, typeName, entityName, departmentName, ownerName, status, missingData } = i;
        return {
          id, contractNo, title, counterparty, typeName, entityName, departmentName, ownerName, status, missingData,
          typeId: c.typeId, entityId: c.entityId, departmentId: c.departmentId, ownerId: c.ownerId,
          side: db.contractTypes.find((t) => t.id === c.typeId)?.side ?? 'Buy',
          checks: checksOf(db, c),
          followUp: followUpOf(db, c.id, today),
        };
      })
      .sort((a, b) => bySeriousness(a, b) || a.title.localeCompare(b.title)),
  };
}

/** The task for the owner, after the same checks as the API. */
export function newFollowUp(db: Db, c: ContractRec, input: DataControlFollowUpInput, today: string): { task: ObligationRec; terms: string } {
  const dueDate = input.dueDate || addDays(today, 14);
  const message = input.message?.trim() ?? '';
  if (dueDate < today) throw invalid('The due date cannot be in the past.', { dueDate: ['The due date cannot be in the past.'] });
  if (message.length > 500) throw invalid('The message can be at most 500 characters.', { message: ['The message can be at most 500 characters.'] });
  if (c.status === 'Expired' || c.status === 'Terminated') throw conflict('This document has ended, so there is nothing to follow up.');
  if (db.obligations.some((o) => o.fromDataControl && o.contractId === c.id && o.status === 'Open')) throw conflict('The owner has already been asked to follow up on this document.');
  const gaps = checkDraft(db, c).filter((d) => d.result !== 'Within');
  if (gaps.length === 0) throw conflict('Every value is within the DAFA standard now.');
  const terms = gaps.map((d) => (d.result === 'Outside' ? `${d.text} (standard: ${d.standard})` : d.text)).join('; ');
  return {
    terms,
    task: { id: newId(), contractId: c.id, description: `Follow up on the DAFA standard: ${terms}${message ? `. ${message}` : ''}`, dueDate, frequencyMonths: null, responsibleId: c.ownerId, status: 'Open', lastCompletedAt: null, fromDataControl: true },
  };
}

export function dataControlCsv(db: Db, rows: DataControlItem[]): Blob {
  const fields = ruledFields(db).filter((f) => f.hasRule || !f.key.startsWith('cf.')).sort((a, b) => Number(b.hasRule) - Number(a.hasRule));
  const result = (d: DataControlCheck | undefined) => (!d ? '' : d.result === 'Outside' ? `Outside (${d.severity})` : d.result === 'NotStated' ? 'Not stated' : d.result);
  return csvBlob(
    ['Document no', 'Title', 'Counterparty', 'Type', 'Entity', 'Department', 'Owner', 'Status', 'Outside standard', ...fields.flatMap((f) => (f.hasRule ? [f.label, `${f.label}: result`, `${f.label}: standard`] : [f.label])), 'Reasons', 'Missing data'],
    rows.map((r) => {
      const values = shownValues(db, recordOf(db, r.id), fields.map((f) => f.key));
      const label = (key: string) => fields.find((f) => f.key === key)?.label ?? key;
      return [
        r.contractNo, r.title, r.counterparty, r.typeName, r.entityName, r.departmentName, r.ownerName, r.status,
        r.checks.filter((d) => d.result === 'Outside').length,
        ...fields.flatMap((f) => {
          const d = r.checks.find((x) => x.field === f.key);
          return f.hasRule ? [values[f.key], result(d), d?.standard] : [values[f.key]];
        }),
        r.checks.filter((d) => d.reason).map((d) => `${label(d.field)}: ${d.value}: ${d.reason}`).join('; '),
        r.missingData.join('; '),
      ];
    }),
  );
}
