import type { DocumentRoleSuggestion } from '../types';

/**
 * December 2026: the mock's version of the API's role suggestion (DocumentRoleDetector), from the
 * file name only: the mock does not read file content. Danish and English keywords.
 */
export function mockRole(fileName: string): DocumentRoleSuggestion {
  const name = fileName.replace(/\.[a-z0-9]+$/i, '').replace(/[_-]+/g, ' ').trim();
  const number = String.raw`(?:\s*(?:no\.?|nr\.?|#)?\s*([0-9]{1,3}(?:\.[0-9]{1,2})?|[A-Z](?![a-z])))?`;
  const amendment = new RegExp(String.raw`(?:^|[^\p{L}])(amendment|addendum|tillæg|tillaeg|allonge|side letter|change order)` + number, 'iu').exec(name);
  if (amendment && amendment.index <= 40) {
    return { kind: 'Amendment', number: amendment[2]?.toUpperCase() ?? null, parentTitle: null, confidence: 0.7, reason: `The file name says “${name}”.` };
  }
  const appendix = new RegExp(String.raw`(?:^|[^\p{L}])((?:under)?bilag|appendix|annex|schedule|exhibit|attachment)` + number, 'iu').exec(name);
  if (appendix && appendix.index <= 40) {
    return { kind: 'Appendix', number: appendix[2]?.toUpperCase() ?? null, parentTitle: null, confidence: 0.7, reason: `The file name says “${name}”.` };
  }
  if (/\b(invoice|faktura|price list|prisliste|purchase order)\b/i.test(name)) {
    return { kind: 'Other', number: null, parentTitle: null, confidence: 0.6, reason: 'It looks like a business document, not a contract.' };
  }
  const contract = /\b(agreement|contract|aftale|kontrakt|lease|nda|dpa)\b/i.test(name);
  return {
    kind: 'Main',
    number: null,
    parentTitle: null,
    confidence: contract ? 0.7 : 0.4,
    reason: contract ? 'It reads like a contract and does not say it is an appendix or amendment.' : 'Nothing in the file says what it is.',
  };
}
