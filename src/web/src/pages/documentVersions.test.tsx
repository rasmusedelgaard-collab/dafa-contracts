import { describe, expect, it } from 'vitest';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { createMockApi } from '../api/mock/mockApi';
import { USER } from '../api/mock/seed';
import type { ContractDocument } from '../api/types';
import { groupDocuments, likelySeries, suggestFromFileName } from '../lib/documents';
import { renderApp, TODAY } from '../test/renderApp';

const doc = (over: Partial<ContractDocument>): ContractDocument => ({
  id: 'd1',
  name: 'SLA.pdf',
  kind: 'Appendix',
  version: 1,
  size: 10,
  uploadedAt: '2026-01-01T09:00:00Z',
  uploadedBy: 'Me',
  seriesId: 's1',
  number: 1,
  title: 'SLA',
  label: 'Appendix 1 – SLA',
  status: 'Final',
  isCurrent: true,
  validFrom: null,
  changeNote: null,
  amendsSeriesId: null,
  ...over,
});

describe('document versions (December 2026)', () => {
  it('groups versions into documents in record order and suggests the likely document for a file', () => {
    const series = groupDocuments([
      doc({ id: 'a1', seriesId: 'app', number: 2, title: 'Prices', label: 'Appendix 2 – Prices', name: 'Appendix 2 – Prices.pdf', isCurrent: false }),
      doc({ id: 'a2', seriesId: 'app', number: 2, title: 'Prices', label: 'Appendix 2 – Prices', name: 'Appendix 2 – Prices 2027.pdf', version: 2 }),
      doc({ id: 'm1', seriesId: 'main', kind: 'Main', number: null, title: 'Supply agreement', label: 'Main document – Supply agreement', name: 'Supply agreement.pdf' }),
      doc({ id: 'm2', seriesId: 'main', kind: 'Main', number: null, title: 'Supply agreement', label: 'Main document – Supply agreement', name: 'Supply agreement v2 draft.pdf', version: 2, status: 'Draft', isCurrent: false }),
    ]);
    expect(series.map((s) => s.label)).toEqual(['Main document – Supply agreement', 'Appendix 2 – Prices']);
    expect(series[0]!.current.id).toBe('m1');
    expect(series[0]!.pendingDraft?.id).toBe('m2');
    expect(series[1]!.current.version).toBe(2);

    expect(likelySeries('Supply agreement v3 FINAL.pdf', series)?.seriesId).toBe('main');
    expect(likelySeries('Appendix 2 - new prices.docx', series)?.seriesId).toBe('app');
    expect(likelySeries('NDA.pdf', series)).toBeNull();
    expect(suggestFromFileName('Appendix 4 – Data processing.pdf')).toEqual({ number: 4, title: 'Data processing' });
  });

  it('a draft does not replace the final version; sets and the as-at view follow the valid versions', async () => {
    const api = createMockApi({ today: TODAY, userId: USER.pet });
    const draft = api.db.contracts.find((c) => c.status === 'Draft')!;
    const first = await api.uploadDocument(draft.id, new File(['v1'], 'Prices.pdf'), 'Appendix', { title: 'Prices', validFrom: '2026-01-01' });
    const prices = first.documents.find((d) => d.name === 'Prices.pdf')!;
    expect(prices).toMatchObject({ label: 'Appendix 1 – Prices', isCurrent: true });
    const withDraft = await api.uploadDocument(draft.id, new File(['v2'], 'Prices draft.pdf'), 'Appendix', { seriesId: prices.seriesId, status: 'Draft', changeNote: 'Proposal' });
    expect(withDraft.documents.find((d) => d.name === 'Prices draft.pdf')!.isCurrent).toBe(false);
    expect(withDraft.documents.find((d) => d.id === prices.id)!.isCurrent).toBe(true);
    await api.uploadDocument(draft.id, new File(['v3'], 'Prices 2027.pdf'), 'Appendix', { seriesId: prices.seriesId, validFrom: '2027-01-01', changeNote: '2027 prices' });

    const versionOn = async (date: string) => (await api.getValidDocuments(draft.id, date)).filter((d) => d.seriesId === prices.seriesId).map((d) => d.version);
    expect(await versionOn('2026-06-30')).toEqual([1]);
    expect(await versionOn('2027-02-01')).toEqual([3]);
    expect(await versionOn('2025-06-30')).toEqual([]);
    const sets = await api.getDocumentSets(draft.id);
    expect(sets[0]).toMatchObject({ reason: 'NewVersion' });
    expect(sets[0]!.items.find((i) => i.seriesId === prices.seriesId)?.version).toBe(3);
  });

  it('the record shows one row per document, and a new version moves the old one into its history', async () => {
    const user = userEvent.setup();
    const rubber = createMockApi({ today: TODAY }).db.contracts.find((c) => c.title === 'Raw material supply – rubber compounds')!;
    renderApp(`/contracts/${rubber.id}`, USER.pet);
    const card = await screen.findByRole('region', { name: 'Documents' });
    await within(card).findByText('Appendix 2 – price list 2026');
    await user.click(within(card).getByRole('button', { name: 'Upload a new version of Appendix 2 – price list 2026' }));
    const dialog = await screen.findByRole('dialog', { name: 'New version of Appendix 2 – price list 2026' });
    await user.upload(within(dialog).getByLabelText('File'), new File(['2027'], 'Price list 2027.pdf', { type: 'application/pdf' }));
    await user.type(within(dialog).getByRole('textbox', { name: 'What changed' }), 'Prices for 2027');
    await user.click(within(dialog).getByRole('button', { name: 'Upload' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    await within(card).findByText('Price list 2027.pdf');
    await user.click(within(card).getByRole('button', { name: /Show version history \(1 older version\)/ }));
    const history = within(card).getByRole('list', { name: 'Version history of Appendix 2 – price list 2026' });
    expect(within(history).getByText('Appendix 2 – price list 2026.pdf')).toBeInTheDocument();
    expect(within(history).getByText('Superseded')).toBeInTheDocument();
  });
});
