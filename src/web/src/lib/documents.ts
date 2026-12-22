import type { ContractDocument } from '../api/types';

/** December 2026: one logical document of a record with its versions (newest first). */
export interface DocumentSeries {
  seriesId: string;
  kind: string;
  number: number | null;
  title: string;
  label: string;
  /** The version that applies now. */
  current: ContractDocument;
  /** A draft newer than the current version, when there is one. */
  pendingDraft: ContractDocument | null;
  versions: ContractDocument[];
}

const KIND_ORDER: Record<string, number> = { Main: 0, Appendix: 1, Amendment: 2, Other: 3, ApprovalLog: 4 };

export const VERSION_STATUS_LABEL = (d: ContractDocument): 'Draft' | 'Final' | 'Signed' | 'Superseded' =>
  d.isCurrent ? d.status : d.status === 'Draft' ? 'Draft' : 'Superseded';

/** Groups the record's files into documents, in record order: main document, appendices, amendments, other, approval logs. */
export function groupDocuments(documents: ContractDocument[]): DocumentSeries[] {
  const bySeries = new Map<string, ContractDocument[]>();
  for (const d of documents) bySeries.set(d.seriesId, [...(bySeries.get(d.seriesId) ?? []), d]);
  return [...bySeries.values()]
    .map((list) => {
      const versions = [...list].sort((a, b) => b.version - a.version);
      const current = versions.find((v) => v.isCurrent) ?? versions[0]!;
      const newest = versions[0]!;
      return {
        seriesId: current.seriesId,
        kind: current.kind,
        number: current.number,
        title: current.title,
        label: current.label,
        current,
        pendingDraft: newest !== current && newest.status === 'Draft' ? newest : null,
        versions,
      };
    })
    .sort((a, b) => (KIND_ORDER[a.kind] ?? 4) - (KIND_ORDER[b.kind] ?? 4) || (a.number ?? 0) - (b.number ?? 0) || a.title.localeCompare(b.title));
}

const NUMBERED = /^\s*(?:appendix|annex|bilag|amendment|tillæg)\s*(\d{1,3})\s*(?:[-–—:.]\s*)?(.*)$/i;
const stem = (name: string) => name.replace(/\.[^.]+$/, '').trim();

/** What a file name suggests: "Appendix 2 – price list.pdf" -> number 2, title "price list". */
export function suggestFromFileName(name: string): { number: number | null; title: string } {
  const m = NUMBERED.exec(stem(name));
  if (m && Number(m[1]) >= 1) return { number: Number(m[1]), title: (m[2] ?? '').trim() || stem(name) };
  return { number: null, title: stem(name) };
}

const words = (s: string) =>
  new Set(
    stem(s)
      .toLowerCase()
      .replace(/\b(v|ver|version)\s*\d+\b/g, ' ')
      .replace(/\b(final|draft|signed|udkast|endelig|underskrevet|copy|kopi)\b/g, ' ')
      .split(/[^a-z0-9æøå]+/)
      .filter((w) => w.length > 1),
  );

/**
 * The document a new file most likely is a version of: the same file name, else the same appendix or
 * amendment number in the name, else most words in common (ignoring "v2", "final", "signed").
 */
export function likelySeries(fileName: string, series: DocumentSeries[]): DocumentSeries | null {
  const exact = series.find((s) => s.versions.some((v) => v.name.toLowerCase() === fileName.toLowerCase()));
  if (exact) return exact;
  const { number } = suggestFromFileName(fileName);
  const kindWord = /^\s*(appendix|annex|bilag)/i.test(fileName) ? 'Appendix' : /^\s*(amendment|tillæg)/i.test(fileName) ? 'Amendment' : null;
  if (number && kindWord) {
    const hit = series.find((s) => s.kind === kindWord && s.number === number);
    if (hit) return hit;
  }
  const mine = words(fileName);
  if (mine.size === 0) return null;
  let best: DocumentSeries | null = null;
  let bestScore = 0;
  for (const s of series) {
    const theirs = new Set([...words(s.current.name), ...words(s.title)]);
    const common = [...mine].filter((w) => theirs.has(w)).length;
    const score = common / Math.max(mine.size, theirs.size);
    if (score > bestScore) {
      best = s;
      bestScore = score;
    }
  }
  return bestScore >= 0.6 ? best : null;
}
