import { describe, expect, it } from 'vitest';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { createMockApi } from '../api/mock/mockApi';
import { USER } from '../api/mock/seed';
import { renderApp, renderWith, TODAY, urlParams } from '../test/renderApp';

const table = () => screen.findByRole('table', { name: 'Documents compared with the DAFA standard' });

describe('Manage > Data control', () => {
  it('is in the menu for an administrator and lists every document', async () => {
    const user = userEvent.setup();
    const api = renderApp('/', USER.pet);
    await user.click(within(await screen.findByRole('navigation', { name: 'Main' })).getByRole('link', { name: 'Data control' }));
    await table();
    expect(screen.getByRole('button', { name: `All documents (${api.db.contracts.length})` })).toBeInTheDocument();
  });

  it('is closed for everyone else, in the menu, on the page and in the API', async () => {
    const api = renderApp('/data-control', USER.ras);
    expect(await screen.findByText('You do not have access to Data control')).toBeInTheDocument();
    expect(within(screen.getByRole('navigation', { name: 'Main' })).queryByRole('link', { name: 'Data control' })).not.toBeInTheDocument();
    await expect(api.admin.getDataControl()).rejects.toMatchObject({ status: 403 });
    await expect(api.admin.exportDataControl()).rejects.toMatchObject({ status: 403 });
  });

  it('shows what differs in the field, and today beside the result at submission', async () => {
    const user = userEvent.setup();
    const api = createMockApi({ today: TODAY, userId: USER.pet });
    const c = api.db.contracts.find((x) => x.title === 'Pallet supply agreement')!;
    c.status = 'Active';
    c.paymentTerms = 'Net 30 days';
    c.deviations = [{ severity: 'None', text: 'Payment terms: Net 30 days', standard: 'At least 14 days', field: 'paymentTerms', result: 'Within', value: 'Net 30 days' }];
    renderWith(api, '/data-control?check=outside&field=paymentTerms&q=Pallet');
    const row = (await within(await table()).findByRole('button', { name: 'Compare Pallet supply agreement' })).closest('tr')!;
    expect(within(row).getByText('High: At least 60 days')).toBeInTheDocument();
    await user.click(within(row).getByRole('button'));
    const detail = await screen.findByRole('region', { name: 'Comparison: Pallet supply agreement' });
    expect(within(detail).getByText('Standard then: At least 14 days')).toBeInTheDocument();
    expect(within(detail).getByRole('link', { name: 'Open document' })).toHaveAttribute('href', `/contracts/${c.id}`);
  });

  it('filters on the result, and a changed rule changes it', async () => {
    const user = userEvent.setup();
    const api = renderApp('/data-control', USER.pet);
    await table();
    const before = (await api.admin.getDataControl({ check: 'outside', field: 'paymentTerms' })).total;
    await user.click(screen.getByRole('button', { name: /^Outside standard/ }));
    await waitFor(() => expect(urlParams().get('check')).toBe('outside'));
    api.db.standardRules!.find((r) => r.field === 'paymentTerms' && r.side === 'Buy')!.minValue = 365;
    expect((await api.admin.getDataControl({ check: 'outside', field: 'paymentTerms' })).total).toBeGreaterThan(before);
  });
});
