import type { ExtractResult, RoleKind } from '../api/types';

/**
 * December 2026, multi-document upload: proposes which uploaded files belong together.
 *
 * Rules (the user checks and changes every proposal before anything is saved):
 * - Files for different counterparties never share a group.
 * - Each main contract starts its own group. Appendices, amendments and other files of the same
 *   counterparty join its main contract; with several main contracts, the one whose title matches
 *   the agreement the file refers to ("Appendix 2 to the Master Supply Agreement").
 * - A file without a counterparty joins a main contract only when its reference matches that
 *   contract's title. A main contract without a counterparty that is clearly a contract gets its own group.
 * - Anything else is left unsorted for the user to place.
 */

export interface ProposedGroup {
  fileIds: string[];
}

export interface Proposal {
  groups: ProposedGroup[];
  unsorted: string[];
}

const LEGAL_SUFFIXES = new Set(['a/s', 'as', 'aps', 'ivs', 'ab', 'asa', 'oy', 'oyj', 'ltd', 'limited', 'plc', 'gmbh', 'ag', 'kg', 'inc', 'llc', 'corp', 'co', 'bv', 'nv', 'sa', 'sas', 'spa', 'srl', 'sp', 'zoo', 'the', 'og', 'and', '&']);

/** "Nordisk Plast ApS" and "NORDISK PLAST A/S" give the same key; an empty name gives ''. */
export function partyKey(name: string | null | undefined): string {
  if (!name) return '';
  const words = name
    .toLowerCase()
    .replace(/a\/s/g, ' a/s ')
    .replace(/[.,;:()"'’`]/g, ' ')
    .split(/\s+/)
    .filter((w) => w && !LEGAL_SUFFIXES.has(w));
  return words.join(' ');
}

function suggestion(file: ExtractResult, field: string): string {
  const s = file.suggestions.find((x) => x.field === field);
  return s ? String(s.value ?? '').trim() : '';
}

export function counterpartyOf(file: ExtractResult): string {
  return suggestion(file, 'counterpartyName');
}

export function titleOf(file: ExtractResult): string {
  return suggestion(file, 'title') || file.fileName.replace(/\.[a-z0-9]+$/i, '');
}

export function kindOf(file: ExtractResult): RoleKind {
  return file.role?.kind ?? 'Main';
}

const STOP = new Set(['the', 'and', 'for', 'of', 'to', 'til', 'om', 'af', 'med', 'agreement', 'aftale', 'contract', 'kontrakt', 'dated', 'dateret']);

function words(value: string): Set<string> {
  return new Set(
    value
      .toLowerCase()
      .split(/[^\p{L}\p{N}]+/u)
      .filter((w) => w.length >= 3 && !STOP.has(w)),
  );
}

/** How much of the shorter title the other one covers, 0..1. */
export function titleMatch(a: string, b: string): number {
  const x = words(a);
  const y = words(b);
  if (x.size === 0 || y.size === 0) return 0;
  let common = 0;
  for (const w of x) if (y.has(w)) common++;
  return common / Math.min(x.size, y.size);
}

const KIND_ORDER: Record<RoleKind, number> = { Main: 0, Appendix: 1, Amendment: 2, Other: 3 };

function numberValue(n: string | null | undefined): number {
  if (!n) return 9999;
  const v = Number.parseFloat(n);
  if (!Number.isNaN(v)) return v;
  return 1000 + n.toUpperCase().charCodeAt(0);
}

/** Main first, then appendices and amendments by number, then the rest. */
export function orderFiles(ids: string[], kinds: Record<string, { kind: RoleKind; number?: string | null }>): string[] {
  return [...ids].sort((a, b) => {
    const ka = kinds[a];
    const kb = kinds[b];
    const k = KIND_ORDER[ka?.kind ?? 'Other'] - KIND_ORDER[kb?.kind ?? 'Other'];
    if (k !== 0) return k;
    return numberValue(ka?.number) - numberValue(kb?.number);
  });
}

export function proposeGroups(files: ExtractResult[]): Proposal {
  const groups: { mainId: string | null; party: string; title: string; fileIds: string[] }[] = [];
  const unsorted: string[] = [];
  const later: ExtractResult[] = [];

  // 1. Main contracts start the groups.
  for (const f of files) {
    if (kindOf(f) !== 'Main') {
      later.push(f);
      continue;
    }
    const party = partyKey(counterpartyOf(f));
    if (!party && (f.role?.confidence ?? 0) < 0.6) {
      later.push(f);
      continue;
    }
    groups.push({ mainId: f.uploadId, party, title: titleOf(f), fileIds: [f.uploadId] });
  }

  // 2. The other files join a main contract, or a group of their own counterparty.
  const leftovers: ExtractResult[] = [];
  for (const f of later) {
    const party = partyKey(counterpartyOf(f));
    const reference = f.role?.parentTitle ?? '';
    const candidates = party ? groups.filter((g) => g.party === party) : groups;
    let target: (typeof groups)[number] | undefined;
    if (candidates.length === 1 && party) {
      target = candidates[0];
    } else if (candidates.length > 0 && reference) {
      const scored = candidates.map((g) => ({ g, score: titleMatch(reference, g.title) })).sort((a, b) => b.score - a.score);
      const best = scored[0];
      const second = scored[1];
      if (best && best.score >= 0.5 && (!second || second.score < best.score)) target = best.g;
    }
    if (target) target.fileIds.push(f.uploadId);
    else if (party) leftovers.push(f);
    else unsorted.push(f.uploadId);
  }

  // 3. Files of a counterparty without a main contract (or with several and no clear match):
  //    one group per counterparty when there is no group for it yet, else left for the user.
  for (const f of leftovers) {
    const party = partyKey(counterpartyOf(f));
    const own = groups.find((g) => g.party === party && g.mainId === null);
    if (own) own.fileIds.push(f.uploadId);
    else if (groups.some((g) => g.party === party)) unsorted.push(f.uploadId);
    else groups.push({ mainId: null, party, title: titleOf(f), fileIds: [f.uploadId] });
  }

  return { groups: groups.map((g) => ({ fileIds: g.fileIds })), unsorted };
}

/** What a group needs before it can be saved, as short sentences. Empty = fine. */
export function groupProblems(fileIds: string[], kinds: Record<string, { kind: RoleKind }>): string[] {
  const mains = fileIds.filter((id) => kinds[id]?.kind === 'Main').length;
  const problems: string[] = [];
  if (fileIds.length === 0) problems.push('The record has no files.');
  else if (mains === 0) problems.push('Mark one file as the main document.');
  else if (mains > 1) problems.push('Only one file can be the main document. Split the others into their own records.');
  return problems;
}
