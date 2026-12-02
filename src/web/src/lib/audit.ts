// Audit log values (docs/CONTRACT_V5.md §5): the API sends canonical text with a type; the UI
// formats per the General settings (dates, separators), shows yes/no and names instead of ids.
import type { AuditChange, AuditEvent } from '../api/types';
import { formatDate, formatDateTime, isIsoDate } from './dates';
import { formatNumber } from './displayFormat';
import { csvBlob } from './csv';

export const EMPTY_VALUE = '–';

function decimals(text: string): number {
  const i = text.indexOf('.');
  return i < 0 ? 0 : Math.min(4, text.length - i - 1);
}

/** One side of a change as the user reads it. `null`/empty -> "–". */
export function formatAuditValue(value: string | null | undefined, change: Pick<AuditChange, 'type' | 'currency'>): string {
  if (value === null || value === undefined || value === '') return EMPTY_VALUE;
  switch (change.type) {
    case 'date':
      return isIsoDate(value) ? formatDate(value) : value;
    case 'datetime':
      return /^\d{4}-\d{2}-\d{2}T/.test(value) ? formatDateTime(value) : value;
    case 'number':
    case 'money': {
      const n = Number(value);
      if (!/^-?\d+(\.\d+)?$/.test(value) || !Number.isFinite(n)) return value;
      const text = formatNumber(n, decimals(value));
      return change.type === 'money' && change.currency ? `${change.currency} ${text}` : text;
    }
    case 'bool': {
      const v = value.toLowerCase();
      return v === 'true' || v === 'yes' ? 'Yes' : v === 'false' || v === 'no' ? 'No' : value;
    }
    case 'list':
      return value
        .split(';')
        .map((x) => x.trim())
        .filter(Boolean)
        .join(', ');
    default:
      return value;
  }
}

/** "End date: 31-03-2027 → 31-03-2028" */
export function describeChange(c: AuditChange): string {
  return `${c.label}: ${formatAuditValue(c.from, c)} → ${formatAuditValue(c.to, c)}`;
}

/** Short text for the collapsed row: the first changes and how many more. */
export function summarizeChanges(changes: AuditChange[] | undefined, max = 2): string {
  const list = changes ?? [];
  if (list.length === 0) return '';
  const head = list.slice(0, max).map((c) => c.label).join(', ');
  return list.length > max ? `${head} and ${list.length - max} more` : head;
}

export const AUDIT_CSV_HEADER = ['When', 'User', 'Area', 'Action', 'Contract no', 'Contract', 'Subject', 'Field', 'From', 'To', 'Text'];

/** One row per change; an event without changes gives one row with empty field columns. */
export function auditCsvRows(events: AuditEvent[], format: (value: string | null, change: AuditChange) => string = (v) => v ?? ''): string[][] {
  const rows: string[][] = [];
  for (const e of events) {
    const base = [e.at, e.who, e.area ?? '', e.actionLabel ?? e.action, e.contractNo ?? '', e.contractTitle ?? '', e.subject ?? ''];
    const changes = e.changes ?? [];
    if (changes.length === 0) rows.push([...base, '', '', '', e.text]);
    for (const c of changes) rows.push([...base, c.label, format(c.from, c), format(c.to, c), e.text]);
  }
  return rows;
}

export function auditCsvBlob(events: AuditEvent[]): Blob {
  return csvBlob(AUDIT_CSV_HEADER, auditCsvRows(events));
}
