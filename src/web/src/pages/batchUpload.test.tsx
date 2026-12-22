// December 2026: multi-document upload. Several files are read, sorted into records (main contract
// with its appendices), reviewed one record at a time and created together.
import { afterEach, describe, expect, it, vi } from 'vitest';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { createMockApi } from '../api/mock/mockApi';
import { USER } from '../api/mock/seed';
import { renderWith, TODAY } from '../test/renderApp';

afterEach(() => {
  localStorage.clear();
  sessionStorage.clear();
  vi.restoreAllMocks();
});

const pdf = (name: string, size = 300_000) => new File([new Uint8Array(size)], name, { type: 'application/pdf' });

describe('Multi-document upload', () => {
  it('sorts a main contract with its appendix apart from another counterparty, then creates both records in one step', async () => {
    const user = userEvent.setup();
    const api = createMockApi({ today: TODAY, userId: USER.tho });
    renderWith(api, '/contracts/new');
    await screen.findByRole('heading', { name: 'New document' });
    const input = document.querySelector<HTMLInputElement>('input[type="file"]')!;
    expect(input).toHaveAttribute('multiple');
    await user.upload(input, [pdf('Freight agreement ScanFreight.pdf'), pdf('Bilag 2 ScanFreight service levels.pdf', 200_000), pdf('Supply agreement Nordisk.pdf', 250_000)]);

    expect(await screen.findByRole('heading', { name: 'Upload several documents' })).toBeInTheDocument();
    const record1 = await screen.findByRole('region', { name: /^Record 1: ScanFreight/ });
    expect(within(record1).getByText('Freight agreement ScanFreight.pdf')).toBeInTheDocument();
    expect(within(record1).getByText('Bilag 2 ScanFreight service levels.pdf')).toBeInTheDocument();
    expect(within(record1).getByRole('combobox', { name: 'What Bilag 2 ScanFreight service levels.pdf is' })).toHaveValue('Appendix');
    expect(within(record1).getByRole('textbox', { name: 'Appendix number of Bilag 2 ScanFreight service levels.pdf' })).toHaveValue('2');
    const record2 = screen.getByRole('region', { name: /^Record 2:/ });
    expect(within(record2).getByText('Supply agreement Nordisk.pdf')).toBeInTheDocument();

    // The working state is kept on the server, so the upload can be resumed.
    const batch = api.db.uploadBatches[0]!;
    await waitFor(() => expect((batch.state as { proposed?: boolean }).proposed).toBe(true));

    await user.click(screen.getByRole('button', { name: 'Review 2 records' }));
    for (let i = 0; i < 2; i++) {
      await screen.findByRole('heading', { name: `Record ${i + 1} of 2` });
      await user.click(await screen.findByRole('button', { name: 'Accept all suggestions' }));
      const department = screen.getByRole('combobox', { name: 'Department' });
      if (!(department as HTMLSelectElement).value) await user.selectOptions(department, (department as HTMLSelectElement).options[1]!.value);
      const coc = within(screen.getByRole('radiogroup', { name: 'Change-of-control clause' })).getByRole('radio', { name: 'No' });
      if (!(coc as HTMLInputElement).checked) await user.click(coc);
      const annual = screen.getByLabelText(/^Annual value/);
      if (!(annual as HTMLInputElement).value) await user.type(annual, '100000');
      await user.click(screen.getByRole('button', { name: /^Reviewed/ }));
    }

    await screen.findByRole('heading', { name: 'Create 2 records' });
    const before = api.db.contracts.length;
    await user.click(screen.getByRole('button', { name: 'Create 2 records' }));
    expect(await screen.findByRole('heading', { name: '2 records created' })).toBeInTheDocument();
    expect(api.db.contracts).toHaveLength(before + 2);
    const scanFreight = api.db.contracts.find((c) => api.db.documents.some((d) => d.contractId === c.id && d.name === 'Bilag 2 ScanFreight service levels.pdf'))!;
    const docs = api.db.documents.filter((d) => d.contractId === scanFreight.id);
    expect(docs.map((d) => [d.name, d.kind]).sort()).toEqual([
      ['Bilag 2 ScanFreight service levels.pdf', 'Appendix'],
      ['Freight agreement ScanFreight.pdf', 'Main'],
    ]);
    expect(api.db.uploadBatches).toHaveLength(0);
    expect(api.db.uploads).toHaveLength(0);
  });

  it('moves a file to a new record and asks for one main document per record', async () => {
    const user = userEvent.setup();
    const api = createMockApi({ today: TODAY, userId: USER.tho });
    renderWith(api, '/contracts/new');
    await screen.findByRole('heading', { name: 'New document' });
    const input = document.querySelector<HTMLInputElement>('input[type="file"]')!;
    await user.upload(input, [pdf('Freight agreement ScanFreight.pdf'), pdf('Bilag 2 ScanFreight.pdf', 200_000)]);
    const record1 = await screen.findByRole('region', { name: /^Record 1:/ });
    await user.selectOptions(within(record1).getByRole('combobox', { name: 'Move Bilag 2 ScanFreight.pdf to' }), 'new');
    const record2 = await screen.findByRole('region', { name: /^Record 2:/ });
    expect(within(record2).getByText('Mark one file as the main document.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Review 2 records' })).toBeDisabled();
    await user.selectOptions(within(record2).getByRole('combobox', { name: 'What Bilag 2 ScanFreight.pdf is' }), 'Main');
    expect(screen.getByRole('button', { name: 'Review 2 records' })).toBeEnabled();
  });

  it('a single file still opens the one-document flow; an unfinished upload can be resumed', async () => {
    const user = userEvent.setup();
    const api = createMockApi({ today: TODAY, userId: USER.tho });
    const batch = await api.createUploadBatch();
    await api.addUploadBatchFile(batch.id, pdf('Lease Nordisk.pdf'));
    renderWith(api, '/contracts/new');
    await screen.findByRole('heading', { name: 'New document' });
    expect(await screen.findByRole('link', { name: /1 file, started/ })).toHaveAttribute('href', `/contracts/new/batch/${batch.id}`);
    const input = document.querySelector<HTMLInputElement>('input[type="file"]')!;
    await user.upload(input, pdf('Freight agreement ScanFreight – draft.pdf'));
    expect(await screen.findByLabelText('Counterparty')).toHaveValue('ScanFreight Logistics A/S');
    expect(api.db.uploadBatches).toHaveLength(1);
  });

  it('another user cannot open the upload', async () => {
    const api = createMockApi({ today: TODAY, userId: USER.tho });
    const batch = await api.createUploadBatch();
    const other = createMockApi({ today: TODAY, userId: USER.pet });
    other.db.uploadBatches.push(...api.db.uploadBatches);
    renderWith(other, `/contracts/new/batch/${batch.id}`);
    expect(await screen.findByText('Upload not found')).toBeInTheDocument();
  });
});
