import { describe, expect, it } from 'vitest';
import type { ExtractResult, RoleKind } from '../api/types';
import { groupProblems, orderFiles, partyKey, proposeGroups, titleMatch } from './batch';

function file(id: string, kind: RoleKind, opts: { party?: string; title?: string; parent?: string; confidence?: number; number?: string } = {}): ExtractResult {
  return {
    uploadId: id,
    fileName: `${id}.pdf`,
    size: 1000,
    pages: 1,
    summary: '',
    deviations: [],
    suggestions: [
      ...(opts.party ? [{ field: 'counterpartyName', value: opts.party, confidence: 0.8 }] : []),
      ...(opts.title ? [{ field: 'title', value: opts.title, confidence: 0.6 }] : []),
    ],
    role: { kind, number: opts.number ?? null, parentTitle: opts.parent ?? null, confidence: opts.confidence ?? 0.8, reason: null },
  };
}

describe('multi-document upload: proposed groups', () => {
  it('treats legal forms and case as the same counterparty', () => {
    expect(partyKey('Nordisk Plast ApS')).toBe(partyKey('NORDISK PLAST A/S'));
    expect(partyKey('Acme Ltd.')).toBe('acme');
    expect(partyKey('')).toBe('');
  });

  it('puts a main contract with its appendix and amendment, and keeps another counterparty apart', () => {
    const p = proposeGroups([
      file('main', 'Main', { party: 'Nordisk Plast ApS', title: 'Master supply agreement' }),
      file('app2', 'Appendix', { party: 'Nordisk Plast A/S', number: '2' }),
      file('amd1', 'Amendment', { party: 'Nordisk Plast', number: '1' }),
      file('nda', 'Main', { party: 'ScanFreight A/S', title: 'NDA' }),
    ]);
    expect(p.groups).toEqual([{ fileIds: ['main', 'app2', 'amd1'] }, { fileIds: ['nda'] }]);
    expect(p.unsorted).toEqual([]);
  });

  it('with two main contracts for one counterparty, follows the reference in the appendix', () => {
    const p = proposeGroups([
      file('supply', 'Main', { party: 'Nordisk Plast', title: 'Master supply agreement' }),
      file('lease', 'Main', { party: 'Nordisk Plast', title: 'Warehouse lease' }),
      file('sla', 'Appendix', { party: 'Nordisk Plast', parent: 'Master Supply Agreement dated 1 March 2024' }),
      file('unclear', 'Appendix', { party: 'Nordisk Plast' }),
    ]);
    expect(p.groups).toEqual([{ fileIds: ['supply', 'sla'] }, { fileIds: ['lease'] }]);
    expect(p.unsorted).toEqual(['unclear']);
  });

  it('places a file without a counterparty only by a clear reference, else leaves it unsorted', () => {
    const p = proposeGroups([
      file('main', 'Main', { party: 'Nordisk Plast', title: 'Rammeaftale om levering af emballage' }),
      file('scan', 'Appendix', { parent: 'Rammeaftale om levering af emballage' }),
      file('loose', 'Appendix'),
      file('unknown', 'Main', { confidence: 0.4 }),
    ]);
    expect(p.groups).toEqual([{ fileIds: ['main', 'scan'] }]);
    expect(p.unsorted).toEqual(['loose', 'unknown']);
  });

  it('gives appendices of a counterparty without a main contract a group of their own', () => {
    const p = proposeGroups([file('a1', 'Appendix', { party: 'Acme Ltd', number: '1' }), file('a2', 'Appendix', { party: 'ACME' , number: '2' })]);
    expect(p.groups).toEqual([{ fileIds: ['a1', 'a2'] }]);
  });

  it('orders a group main first, then appendices and amendments by number', () => {
    const kinds = { a: { kind: 'Appendix' as const, number: '10' }, b: { kind: 'Appendix' as const, number: '2' }, m: { kind: 'Main' as const }, x: { kind: 'Amendment' as const, number: '1' }, o: { kind: 'Other' as const } };
    expect(orderFiles(['o', 'a', 'x', 'b', 'm'], kinds)).toEqual(['m', 'b', 'a', 'x', 'o']);
  });

  it('asks for exactly one main document per record', () => {
    expect(groupProblems(['a'], { a: { kind: 'Appendix' } })).toEqual(['Mark one file as the main document.']);
    expect(groupProblems(['a', 'b'], { a: { kind: 'Main' }, b: { kind: 'Main' } })[0]).toMatch(/Only one file/);
    expect(groupProblems(['a', 'b'], { a: { kind: 'Main' }, b: { kind: 'Appendix' } })).toEqual([]);
  });

  it('matches titles on shared words, not on filler words', () => {
    expect(titleMatch('Master Supply Agreement dated 1 March 2024', 'Master supply agreement')).toBe(1);
    expect(titleMatch('Warehouse lease', 'Master supply agreement')).toBe(0);
  });
});
