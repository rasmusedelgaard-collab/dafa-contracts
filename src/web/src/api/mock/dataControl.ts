// Manage > Data control in the mock (December 2026): same filters, results and order as the API's DataControlService.
import { csvBlob } from '../../lib/csv';
import { standardFields } from '../../lib/standard';
import type { ContractQuery, DataControlCheck, DataControlField, DataControlItem, DataControlPage, DataControlQuery, Deviation, Id } from '../types';
import type { ContractRec, Db } from './db';
import { invalid } from './problems';
import { filterRows, pageRows, sortRows, type RegisterRow } from './query';
import { checkStandard, shownValues, standardRulesOf } from './standard';

const isOpen = (d: Deviation) => d.result === 'NotStated' || d.result === 'Check';

function matches(item: DataControlItem, check: DataControlCheck, field: string | undefined): boolean {
  const items = field ? item.deviations.filter((d) => d.field === field) : item.deviations;
  if (check === 'outside') return items.some((d) => d.result === 'Outside');
  if (check === 'open') return items.some(isOpen);
  if (check === 'within') return items.length > 0 && items.every((d) => d.result === 'Within');
  return check === 'missing' ? item.missingData.length > 0 : true;
}

/** High counts before any number of Medium, Medium before any number of Low. */
function bySeriousness(a: DataControlItem, b: DataControlItem): number {
  const weight = (i: DataControlItem) => [...(['High', 'Medium', 'Low'] as const).map((s) => i.deviations.filter((d) => d.result === 'Outside' && d.severity === s).length), i.deviations.filter(isOpen).length];
  const x = weight(a);
  const y = weight(b);
  const at = x.findIndex((n, i) => n !== y[i]);
  return at < 0 ? 0 : (y[at] ?? 0) - (x[at] ?? 0);
}

export function dataControl(db: Db, contracts: { record: ContractRec; row: RegisterRow }[], query: DataControlQuery, userId: Id, today: string): { rows: DataControlItem[]; page: DataControlPage } {
  const covered = new Set(standardRulesOf(db).filter((r) => r.isActive).map((r) => r.field));
  const fields: DataControlField[] = standardFields(db.customFields.filter((f) => f.isActive))
    .filter((f) => !f.key.startsWith('cf.') || covered.has(f.key))
    .map((f) => ({ key: f.key, label: f.label, hasRule: covered.has(f.key) }))
    .sort((a, b) => Number(b.hasRule) - Number(a.hasRule));
  const { check = 'all', field, sort = 'standard', ...rest } = query;
  if (field && !fields.some((f) => f.key === field)) throw invalid('Unknown field.', { field: ['Unknown field.'] });
  const byStandard = sort.replace('-', '') === 'standard';
  const records = new Map(contracts.map((c) => [c.record.id, c.record]));
  let rows = sortRows(filterRows(contracts.map((c) => c.row), rest as ContractQuery, userId, { today, customFields: db.customFields }), byStandard ? 'title' : sort).map(({ item }): DataControlItem => {
    const c = records.get(item.id)!;
    const deviations = checkStandard(db, { ...c, openEnded: c.endDate === null }).map((d) => {
      const reason = d.result === 'Outside' ? c.deviationReasons?.find((r) => r.field === d.field && r.value === d.value)?.reason : undefined;
      return reason ? { ...d, reason } : d;
    });
    const kept = c.status === 'Draft' ? [] : c.deviations.filter((d) => d.result);
    return { ...item, values: shownValues(db, c, fields.map((f) => f.key)), deviations, atSubmission: kept.length ? structuredClone(kept) : null };
  });
  if (field) rows = rows.filter((r) => r.deviations.some((d) => d.field === field));
  const count = (c: DataControlCheck) => rows.filter((r) => matches(r, c, field)).length;
  const counts = { all: rows.length, outside: count('outside'), open: count('open'), within: count('within'), missing: count('missing') };
  rows = rows.filter((r) => matches(r, check, field));
  if (byStandard) rows.sort((a, b) => (sort.startsWith('-') ? -1 : 1) * bySeriousness(a, b));
  return { rows, page: { ...pageRows(rows, query.page, query.pageSize), fields, counts } };
}

export function dataControlCsv(rows: DataControlItem[], fields: DataControlField[]): Blob {
  const result = (d: Deviation | undefined) => (!d ? '' : d.result === 'Outside' ? `Outside (${d.severity})` : d.result === 'NotStated' ? 'Not stated' : (d.result ?? ''));
  return csvBlob(
    ['Document no', 'Title', 'Counterparty', 'Type', 'Entity', 'Department', 'Owner', 'Status', 'Outside standard', ...fields.flatMap((f) => (f.hasRule ? [f.label, `${f.label}: result`, `${f.label}: standard`] : [f.label])), 'Reasons', 'Missing data'],
    rows.map((r) => [
      r.contractNo, r.title, r.counterparty, r.typeName, r.entityName, r.departmentName, r.ownerName, r.status,
      r.deviations.filter((d) => d.result === 'Outside').length,
      ...fields.flatMap((f) => {
        const d = r.deviations.find((x) => x.field === f.key);
        return f.hasRule ? [r.values[f.key], result(d), d?.standard] : [r.values[f.key]];
      }),
      r.deviations.filter((d) => d.reason).map((d) => `${d.text}: ${d.reason}`).join('; '),
      r.missingData.join('; '),
    ]),
  );
}
