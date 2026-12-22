/**
 * December 2026: document identity and version control in the mock, as the API does it
 * (DocumentWriter, DocumentVersioning, DocumentVersionBackfill).
 */
import type { ContractDocument, DocumentKind, DocumentSet, DocumentSetItem, DocumentVersionStatus, Id } from '../types';
import { newId, type Db, type DocumentRec, type DocumentSetRec } from './db';
import { invalid } from './problems';

export const isNumbered = (kind: string) => kind === 'Appendix' || kind === 'Amendment';

const KIND_LABEL: Record<string, string> = { Main: 'Main document', Appendix: 'Appendix', Amendment: 'Amendment', ApprovalLog: 'Approval log', Other: 'Other' };
export const kindLabel = (kind: string) => KIND_LABEL[kind] ?? 'Other';

const NUMBERED = /^\s*(?:appendix|annex|bilag|amendment|tillæg)\s*(\d{1,3})\s*(?:[-–—:.]\s*)?(.*)$/i;

const stem = (name: string) => name.replace(/\.[^.]+$/, '').trim();

/** "Appendix 2 – price list 2026.pdf" -> { number: 2, title: 'price list 2026' }. */
export function parseNumberedName(name: string): { number: number | null; title: string | null } {
  const m = NUMBERED.exec(stem(name));
  if (!m) return { number: null, title: null };
  const n = Number(m[1]);
  return n >= 1 ? { number: n, title: (m[2] ?? '').trim() || null } : { number: null, title: null };
}

export const titleFromName = (name: string) => stem(name).slice(0, 200) || 'Document';

export function label(kind: string, number: number | null | undefined, title: string | null | undefined): string {
  const head = kindLabel(kind) + (isNumbered(kind) && number ? ` ${number}` : '');
  if (kind === 'ApprovalLog' || !title) return head;
  return kind === 'Other' ? title : `${head} – ${title}`;
}

const KIND_ORDER: Record<string, number> = { Main: 0, Appendix: 1, Amendment: 2, Other: 3, ApprovalLog: 4 };
const order = (a: DocumentRec, b: DocumentRec) =>
  (KIND_ORDER[a.kind] ?? 4) - (KIND_ORDER[b.kind] ?? 4) || (a.number ?? 0) - (b.number ?? 0) || (a.title ?? a.name).localeCompare(b.title ?? b.name);

const sets = (db: Db) => (db.documentSets ??= []);

function snapshot(docs: DocumentRec[]): DocumentSetItem[] {
  return docs
    .filter((d) => d.isCurrent)
    .sort(order)
    .map((d) => ({
      seriesId: d.seriesId ?? d.id,
      documentId: d.id,
      kind: d.kind,
      number: d.number ?? null,
      title: d.title ?? titleFromName(d.name),
      label: label(d.kind, d.number, d.title),
      name: d.name,
      version: d.version,
      status: d.status ?? 'Final',
    }));
}

function addSet(db: Db, contractId: Id, reason: string, createdBy: Id | null, note: string | null, at: string) {
  const mine = sets(db).filter((s) => s.contractId === contractId);
  const rec: DocumentSetRec = {
    id: newId(),
    contractId,
    number: Math.max(0, ...mine.map((s) => s.number)) + 1,
    createdAt: at,
    createdBy,
    reason,
    isBaseline: reason === 'Signed' || reason === 'Amendment',
    note,
    items: snapshot(db.documents.filter((d) => d.contractId === contractId)),
  };
  sets(db).push(rec);
  return rec;
}

/** Seeded rows (and rows from before version control) get their identity by file name, as the start-up back-fill does. */
export function normalize(db: Db, contractId: Id, at: string) {
  const docs = db.documents.filter((d) => d.contractId === contractId);
  const loose = docs.filter((d) => !d.seriesId);
  if (loose.length === 0) return;
  const taken: Record<string, Set<number>> = { Appendix: new Set(), Amendment: new Set() };
  for (const d of docs) if (d.seriesId && d.number && taken[d.kind]) taken[d.kind]!.add(d.number);
  const groups = new Map<string, DocumentRec[]>();
  for (const d of loose) groups.set(d.name, [...(groups.get(d.name) ?? []), d]);
  const ordered = [...groups.values()].sort((a, b) => Math.min(...a.map((d) => Date.parse(d.uploadedAt))) - Math.min(...b.map((d) => Date.parse(d.uploadedAt))));
  for (const group of ordered) {
    const versions = group.sort((a, b) => a.version - b.version);
    const latest = versions[versions.length - 1]!;
    const seriesId = newId();
    let number: number | null = null;
    let title = titleFromName(latest.name);
    if (isNumbered(latest.kind)) {
      const parsed = parseNumberedName(latest.name);
      const used = taken[latest.kind]!;
      if (parsed.number && !used.has(parsed.number)) {
        number = parsed.number;
        title = parsed.title ?? title;
      } else number = Math.max(0, ...used) + 1;
      used.add(number);
    }
    for (const v of versions) {
      Object.assign(v, { seriesId, kind: latest.kind, number, title, status: v.status ?? 'Final', isCurrent: v === latest, validFrom: v.validFrom ?? null, changeNote: v.changeNote ?? null, amendsSeriesId: v.amendsSeriesId ?? null });
    }
  }
  addSet(db, contractId, 'Migration', null, 'Documents from before version control: each file name became one document.', at);
}

export function toDocument(d: DocumentRec, userName: (id: Id) => string): ContractDocument {
  return {
    id: d.id,
    name: d.name,
    kind: d.kind,
    version: d.version,
    size: d.size,
    uploadedAt: d.uploadedAt,
    uploadedBy: userName(d.uploadedBy),
    seriesId: d.seriesId ?? d.id,
    number: d.number ?? null,
    title: d.title ?? titleFromName(d.name),
    label: label(d.kind, d.number, d.title ?? titleFromName(d.name)),
    status: d.status ?? 'Final',
    isCurrent: d.isCurrent ?? true,
    validFrom: d.validFrom ?? null,
    changeNote: d.changeNote ?? null,
    amendsSeriesId: d.amendsSeriesId ?? null,
  };
}

export interface AddVersionInput {
  seriesId?: Id;
  number?: number;
  title?: string;
  status?: DocumentVersionStatus;
  validFrom?: string;
  changeNote?: string;
  amendsSeriesId?: Id;
  rejectDuplicate?: boolean;
  setReason?: string;
  setNote?: string;
}

/** The writer: a new document, or a version of one (input.seriesId; without input, the same file name). */
export function addVersion(
  db: Db,
  contractId: Id,
  name: string,
  kind: DocumentKind,
  file: { blob: Blob | null; size: number; text?: string },
  uploadedBy: Id,
  at: string,
  input?: AddVersionInput,
): DocumentRec {
  normalize(db, contractId, at);
  const existing = db.documents.filter((d) => d.contractId === contractId);
  let series: DocumentRec[];
  if (input?.seriesId) {
    series = existing.filter((d) => d.seriesId === input.seriesId);
    if (series.length === 0) throw invalid('The document to add a version to is not on this record.', { seriesId: ['Unknown'] });
    kind = series[0]!.kind;
  } else if (!input) {
    const same = existing.find((d) => d.name === name);
    series = same ? existing.filter((d) => d.seriesId === same.seriesId) : [];
  } else series = [];
  const head = [...series].sort((a, b) => b.version - a.version)[0];

  const other = existing.find((d) => d.name === name && !series.includes(d));
  if (other) throw invalid(`A file named ${name} is already on this record as ${label(other.kind, other.number, other.title)}. Upload it as a new version of that document, or rename the file.`, { file: ['Taken'] });

  let number = head?.number ?? null;
  let title = head?.title ?? titleFromName(name);
  let amends = head?.amendsSeriesId ?? null;
  if (!head) {
    if (isNumbered(kind)) {
      const taken = new Set(existing.filter((d) => d.kind === kind && d.number).map((d) => d.number!));
      if (input?.number !== undefined) {
        if (!Number.isInteger(input.number) || input.number < 1 || input.number > 999) throw invalid('Enter a number from 1 to 999.', { number: ['Range'] });
        if (taken.has(input.number)) throw invalid(`${kindLabel(kind)} ${input.number} is already on this record. Upload a new version of it, or choose another number.`, { number: ['Taken'] });
        number = input.number;
      } else {
        const parsed = parseNumberedName(name).number;
        number = parsed && !taken.has(parsed) ? parsed : Math.max(0, ...taken) + 1;
      }
    }
    title = input?.title?.trim().slice(0, 200) || (isNumbered(kind) ? parseNumberedName(name).title : null) || titleFromName(name);
    if (kind === 'Amendment' && input?.amendsSeriesId) {
      if (!existing.some((d) => d.seriesId === input.amendsSeriesId)) throw invalid('The document this amends is not on this record.', { amendsSeriesId: ['Unknown'] });
      amends = input.amendsSeriesId;
    }
  }

  const status = input?.status ?? 'Final';
  const version = head ? Math.max(...series.map((d) => d.version)) + 1 : 1;
  const doc: DocumentRec = {
    id: newId(),
    contractId,
    name,
    kind,
    storeKey: `mock/${contractId}/${name}/v${version}`,
    version,
    size: file.size,
    uploadedBy,
    uploadedAt: at,
    blob: file.blob,
    text: file.text ?? '',
    seriesId: head?.seriesId ?? newId(),
    number,
    title,
    status,
    isCurrent: true,
    validFrom: input?.validFrom || null,
    changeNote: input?.changeNote?.trim() || null,
    amendsSeriesId: amends,
  };
  // A finished version replaces everything before it; a draft only replaces earlier drafts.
  const currentFinished = series.find((d) => d.isCurrent && d.status !== 'Draft');
  const becomesCurrent = status !== 'Draft' || !currentFinished;
  for (const older of series) older.isCurrent = !becomesCurrent && older === currentFinished;
  doc.isCurrent = becomesCurrent;
  db.documents.push(doc);
  if (becomesCurrent) {
    const reason = input?.setReason ?? (head ? 'NewVersion' : kind === 'Amendment' ? 'Amendment' : 'Upload');
    addSet(db, contractId, reason, uploadedBy, input?.setNote ?? null, at);
  }
  return doc;
}

export function documentSets(db: Db, contractId: Id, userName: (id: Id) => string, at: string): DocumentSet[] {
  normalize(db, contractId, at);
  return sets(db)
    .filter((s) => s.contractId === contractId)
    .sort((a, b) => b.number - a.number)
    .map((s) => ({ id: s.id, number: s.number, createdAt: s.createdAt, createdBy: s.createdBy ? userName(s.createdBy) : 'System', reason: s.reason, isBaseline: s.isBaseline, note: s.note, items: s.items.map((i) => ({ ...i })) }));
}

/** The highest non-draft version of each document that had taken effect by a date. */
export function validAsAt(db: Db, contractId: Id, asAt: string, at: string): DocumentRec[] {
  normalize(db, contractId, at);
  const best = new Map<Id, DocumentRec>();
  for (const d of db.documents.filter((x) => x.contractId === contractId)) {
    const from = d.validFrom ?? d.uploadedAt.slice(0, 10);
    if (d.status === 'Draft' || from > asAt) continue;
    const key = d.seriesId ?? d.id;
    const seen = best.get(key);
    if (!seen || d.version > seen.version) best.set(key, d);
  }
  return [...best.values()].sort(order);
}
