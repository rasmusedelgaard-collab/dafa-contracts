// Deep link from the CRM: "Open in DAFA Contracts" opens /customers/by-erp/{erpCustomerId}.
import { afterEach, describe, expect, it, vi } from 'vitest';
import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { ApiError } from '../api/api';
import { createMockApi } from '../api/mock/mockApi';
import { USER } from '../api/mock/seed';
import { entraLoginUrl } from '../app/signin';
import { renderApp, renderWith, router, TODAY } from '../test/renderApp';

describe('CRM deep link /customers/by-erp/:erpId', () => {
  afterEach(() => vi.restoreAllMocks());

  it('opens the counterparty page of the customer with that ERP id', async () => {
    const api = renderApp('/customers/by-erp/V10040');
    const nordpolymer = api.db.suppliers.find((s) => s.externalId === 'V10040')!;
    expect(await screen.findByRole('heading', { name: nordpolymer.name })).toBeInTheDocument();
    expect(router.pathname).toBe(`/counterparties/${nordpolymer.id}`);
  });

  it('matches the ERP id regardless of letter case and decodes the address', async () => {
    const api = renderApp(`/customers/by-erp/${encodeURIComponent('v10040')}`);
    const id = api.db.suppliers.find((s) => s.externalId === 'V10040')!.id;
    await waitFor(() => expect(router.pathname).toBe(`/counterparties/${id}`));
  });

  it('says "Customer not found in DAFA Contracts" for an unknown ERP id', async () => {
    renderApp('/customers/by-erp/NO-SUCH-ID');
    expect(await screen.findByRole('heading', { name: 'Customer not found in DAFA Contracts' })).toBeInTheDocument();
    expect(screen.getByText(/NO-SUCH-ID/)).toBeInTheDocument();
    expect(router.pathname).toBe('/customers/by-erp/NO-SUCH-ID');
  });

  it('does not resolve a deactivated counterparty', async () => {
    const api = createMockApi({ today: TODAY, userId: USER.ras });
    api.db.suppliers.find((s) => s.externalId === 'V10040')!.isActive = false;
    renderWith(api, '/customers/by-erp/V10040');
    expect(await screen.findByRole('heading', { name: 'Customer not found in DAFA Contracts' })).toBeInTheDocument();
  });

  it('reports duplicates instead of guessing', async () => {
    const api = createMockApi({ today: TODAY, userId: USER.ras });
    const [a, b] = api.db.suppliers;
    a!.externalId = 'DUP-1';
    b!.externalId = 'DUP-1';
    renderWith(api, '/customers/by-erp/DUP-1');
    expect(await screen.findByRole('heading', { name: 'More than one customer matches' })).toBeInTheDocument();
  });

  it('shows "no access" and no customer data when the API refuses', async () => {
    const api = createMockApi({ today: TODAY, userId: USER.ras });
    vi.spyOn(api, 'getCounterpartyByExternalId').mockRejectedValue(new ApiError({ title: 'Forbidden', status: 403 }));
    const page = vi.spyOn(api, 'getCounterparty');
    renderWith(api, '/customers/by-erp/V10040');
    expect(await screen.findByRole('heading', { name: 'No access' })).toBeInTheDocument();
    expect(page).not.toHaveBeenCalled();
    expect(screen.queryByText(/Nordpolymer/)).not.toBeInTheDocument();
  });

  it('keeps the row access rules on the page it opens', async () => {
    const api = renderApp('/customers/by-erp/V10040', USER.ann);
    const nordpolymer = api.db.suppliers.find((s) => s.externalId === 'V10040')!;
    expect(await screen.findByRole('heading', { name: nordpolymer.name })).toBeInTheDocument();
    await waitFor(() => expect(router.pathname).toBe(`/counterparties/${nordpolymer.id}`));
    expect((await api.getCounterparty(nordpolymer.id)).contracts).toHaveLength(0);
  });

  it('signs in first, then continues to the customer (Dev sign-in)', async () => {
    const user = userEvent.setup();
    const api = createMockApi({ today: TODAY });
    await api.logout();
    renderWith(api, '/customers/by-erp/V10040');
    await user.click(await screen.findByRole('button', { name: /Rasmus Holm/ }));
    const id = api.db.suppliers.find((s) => s.externalId === 'V10040')!.id;
    await waitFor(() => expect(router.pathname).toBe(`/counterparties/${id}`));
  });

  it('returns to the deep link after Entra sign-in', () => {
    expect(entraLoginUrl('/customers/by-erp/C%2F1001')).toBe('/api/auth/login?returnUrl=%2Fcustomers%2Fby-erp%2FC%252F1001');
  });
});
