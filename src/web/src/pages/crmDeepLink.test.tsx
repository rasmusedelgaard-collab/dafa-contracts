// Deep link from the CRM: "Open in DAFA Contracts" opens /customers/by-erp/{erpCustomerId}.
import { afterEach, describe, expect, it, vi } from 'vitest';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { ApiError } from '../api/api';
import { createMockApi, type MockApi } from '../api/mock/mockApi';
import { USER } from '../api/mock/seed';
import { entraLoginUrl } from '../app/signin';
import { renderApp, renderWith, router, TODAY } from '../test/renderApp';

describe('CRM deep link /customers/by-erp/:erpId', () => {
  afterEach(() => vi.restoreAllMocks());

  // December 2026: the link resolves the ERP customer number only; vendor numbers are their own series.
  const customerNo = '10040';
  const customerOf = (api: MockApi, no = customerNo) => api.db.suppliers.find((s) => s.erpCustomerNo === no)!;

  it('opens the counterparty page of the customer with that ERP customer number, on its sell-side contracts', async () => {
    const api = renderApp(`/customers/by-erp/${customerNo}`);
    const customer = customerOf(api);
    expect(await screen.findByRole('heading', { name: customer.name })).toBeInTheDocument();
    expect(router.pathname).toBe(`/counterparties/${customer.id}`);
    expect(router.search).toBe('?side=Sell');
    expect((await screen.findAllByText('Framework supply agreement – window and door seals')).length).toBeGreaterThan(0);
  });

  it('never opens a vendor that has the same number', async () => {
    const api = createMockApi({ today: TODAY, userId: USER.ras });
    const vendor = api.db.suppliers.find((s) => s.externalId === 'V10040')!;
    vendor.externalId = customerNo;
    renderWith(api, `/customers/by-erp/${customerNo}`);
    await waitFor(() => expect(router.pathname).toBe(`/counterparties/${customerOf(api).id}`));
    renderWith(createMockApi({ today: TODAY, userId: USER.ras }), '/customers/by-erp/V10040');
    expect(await screen.findByRole('heading', { name: 'Customer not found in DAFA Contracts' })).toBeInTheDocument();
  });

  it('opens a supplier that is also a customer by its customer number', async () => {
    const api = renderApp('/customers/by-erp/40310');
    const both = customerOf(api, '40310');
    expect(both.name).toBe('Great Lakes Warehousing LLC');
    await waitFor(() => expect(router.pathname).toBe(`/counterparties/${both.id}`));
    // Both sides exist, so the page offers the toggle; the link starts on the sell side.
    const toggle = await screen.findByRole('group', { name: 'Show contracts' });
    expect(within(toggle).getByRole('button', { name: 'Sell side' })).toHaveAttribute('aria-pressed', 'true');
    expect((await screen.findAllByText('Distribution agreement – North America')).length).toBeGreaterThan(0);
  });

  it('matches the ERP customer number regardless of letter case and decodes the address', async () => {
    const api = createMockApi({ today: TODAY, userId: USER.ras });
    api.db.suppliers.find((s) => s.erpCustomerNo === customerNo)!.erpCustomerNo = 'K/10040';
    renderWith(api, `/customers/by-erp/${encodeURIComponent('k/10040')}`);
    const id = api.db.suppliers.find((s) => s.erpCustomerNo === 'K/10040')!.id;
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
    customerOf(api).isActive = false;
    renderWith(api, `/customers/by-erp/${customerNo}`);
    expect(await screen.findByRole('heading', { name: 'Customer not found in DAFA Contracts' })).toBeInTheDocument();
  });

  it('reports duplicates instead of guessing', async () => {
    const api = createMockApi({ today: TODAY, userId: USER.ras });
    const [a, b] = api.db.suppliers.filter((s) => s.kind === 'Customer');
    a!.erpCustomerNo = 'DUP-1';
    b!.erpCustomerNo = 'DUP-1';
    renderWith(api, '/customers/by-erp/DUP-1');
    expect(await screen.findByRole('heading', { name: 'More than one customer matches' })).toBeInTheDocument();
  });

  it('shows "no access" and no customer data when the API refuses', async () => {
    const api = createMockApi({ today: TODAY, userId: USER.ras });
    vi.spyOn(api, 'getCounterpartyByErpCustomerNo').mockRejectedValue(new ApiError({ title: 'Forbidden', status: 403 }));
    const page = vi.spyOn(api, 'getCounterparty');
    renderWith(api, `/customers/by-erp/${customerNo}`);
    expect(await screen.findByRole('heading', { name: 'No access' })).toBeInTheDocument();
    expect(page).not.toHaveBeenCalled();
    expect(screen.queryByText(/Skandinavisk/)).not.toBeInTheDocument();
  });

  it('keeps the row access rules on the page it opens', async () => {
    // Anna manages DAFA Sverige AB only; this customer's contract is with DAFA A/S.
    const api = renderApp(`/customers/by-erp/${customerNo}`, USER.ann);
    const customer = customerOf(api);
    expect(await screen.findByRole('heading', { name: customer.name })).toBeInTheDocument();
    await waitFor(() => expect(router.pathname).toBe(`/counterparties/${customer.id}`));
    expect((await api.getCounterparty(customer.id)).contracts).toHaveLength(0);
  });

  it('signs in first, then continues to the customer (Dev sign-in)', async () => {
    const user = userEvent.setup();
    const api = createMockApi({ today: TODAY });
    await api.logout();
    renderWith(api, `/customers/by-erp/${customerNo}`);
    await user.click(await screen.findByRole('button', { name: /Rasmus Holm/ }));
    const id = customerOf(api).id;
    await waitFor(() => expect(router.pathname).toBe(`/counterparties/${id}`));
  });

  it('returns to the deep link after Entra sign-in', () => {
    expect(entraLoginUrl('/customers/by-erp/C%2F1001')).toBe('/api/auth/login?returnUrl=%2Fcustomers%2Fby-erp%2FC%252F1001');
  });
});
