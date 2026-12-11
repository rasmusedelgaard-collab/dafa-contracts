// December 2026: customers and customer contracts (contract type side, ERP customer number, spend vs revenue).
import { describe, expect, it } from 'vitest';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { createMockApi } from '../api/mock/mockApi';
import { USER } from '../api/mock/seed';
import { renderApp, router, TODAY, urlParams } from '../test/renderApp';

describe('customer contracts', () => {
  it('the register filters by side and lists only sell-side contracts', async () => {
    const api = renderApp('/contracts?side=Sell');
    const sell = new Set(api.db.contractTypes.filter((t) => t.side === 'Sell').map((t) => t.id));
    const expected = api.db.contracts.filter((c) => sell.has(c.typeId) && c.status === 'Active');
    expect(expected.length).toBeGreaterThan(0);
    for (const c of expected) expect((await screen.findAllByText(c.title)).length).toBeGreaterThan(0);
    expect(screen.queryByText('Raw material supply – rubber compounds')).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Sell side/ })).toBeInTheDocument();
  });

  it('the overview keeps spend and revenue apart and ranks customers separately', async () => {
    const user = userEvent.setup();
    renderApp('/overview');
    expect(await screen.findByText('Annual spend')).toBeInTheDocument();
    expect(screen.getByText('Annual revenue')).toBeInTheDocument();
    expect(screen.queryByText('Annual value', { selector: '.kpi__label' })).not.toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'Top 10 suppliers' })).toBeInTheDocument();
    await user.click(within(screen.getByRole('group', { name: 'Rank' })).getByRole('button', { name: 'Customers' }));
    expect(await screen.findByRole('heading', { name: 'Top 10 customers' })).toBeInTheDocument();
    expect(screen.getAllByText('Skandinavisk Dør & Vindue A/S').length).toBeGreaterThan(0);
    await user.click(screen.getByText('Annual revenue'));
    await waitFor(() => expect(urlParams().get('side')).toBe('Sell'));
  });

  it('a counterparty gets an ERP customer number only as a customer, in its own number series', async () => {
    const user = userEvent.setup();
    const api = renderApp('/settings/counterparties', USER.pet);
    await user.click(await screen.findByRole('button', { name: 'Add' }));
    const dialog = await screen.findByRole('dialog', { name: 'Add counterparty' });
    expect(within(dialog).queryByLabelText(/ERP customer no/)).not.toBeInTheDocument();
    await user.type(within(dialog).getByLabelText('Name'), 'New Window Customer A/S');
    await user.selectOptions(within(dialog).getByLabelText('Kind'), 'CustomerAndSupplier');
    // The vendor number may be the same as another company's customer number: separate series.
    await user.type(within(dialog).getByLabelText(/ERP vendor no/), '10040');
    await user.type(within(dialog).getByLabelText(/ERP customer no/), '99001');
    await user.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(api.db.suppliers.some((s) => s.name === 'New Window Customer A/S')).toBe(true));
    const saved = api.db.suppliers.find((s) => s.name === 'New Window Customer A/S')!;
    expect(saved).toMatchObject({ kind: 'CustomerAndSupplier', externalId: '10040', erpCustomerNo: '99001' });
  });

  it('refuses a second active customer with the same ERP customer number', async () => {
    const api = createMockApi({ today: TODAY, userId: USER.pet });
    await expect(
      api.admin.createCounterparty({ name: 'Copy A/S', country: 'DK', vatNo: null, kind: 'Customer', externalId: null, erpCustomerNo: '10040', city: null, email: null, phone: null, isActive: true }),
    ).rejects.toMatchObject({ status: 409 });
    await expect(
      api.admin.createCounterparty({ name: 'Plain Supplier A/S', country: 'DK', vatNo: null, kind: 'Supplier', externalId: null, erpCustomerNo: 'K-1', city: null, email: null, phone: null, isActive: true }),
    ).rejects.toMatchObject({ status: 400 });
  });

  it('contract types show their side, and an administrator can change it', async () => {
    const user = userEvent.setup();
    const api = renderApp('/settings/contract-types', USER.pet);
    const list = await screen.findByRole('list', { name: 'Contract types' });
    const nda = within(list).getByText('NDA').closest('li')!;
    expect(within(nda as HTMLElement).getByText('Neutral')).toBeInTheDocument();
    await user.click(within(nda as HTMLElement).getByRole('button', { name: 'Edit NDA' }));
    const dialog = await screen.findByRole('dialog', { name: 'Edit contract type' });
    await user.selectOptions(within(dialog).getByLabelText('Side'), 'Sell');
    await user.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(api.db.contractTypes.find((t) => t.name === 'NDA')?.side).toBe('Sell'));
  });

  it('approval rules can be limited to a side; a sell-side contract gets the sell-side rule', async () => {
    const api = createMockApi({ today: TODAY, userId: USER.kar });
    const sellType = api.db.contractTypes.find((t) => t.side === 'Sell')!;
    const buyType = api.db.contractTypes.find((t) => t.side === 'Buy')!;
    const entityId = api.db.entities[1]!.id;
    const sales = api.db.departments.find((d) => d.name === 'Sales')!.id;
    const sell = await api.previewApproval({ entityId, typeId: sellType.id, departmentId: sales, value: 100_000 });
    expect(sell.ruleName).toBe('Sell side under DKK 5m');
    const big = await api.previewApproval({ entityId, typeId: sellType.id, departmentId: sales, value: 6_000_000 });
    expect(big.ruleName).toBe('Sell side DKK 5m and over');
    const buy = await api.previewApproval({ entityId, typeId: buyType.id, departmentId: sales, value: 100_000 });
    expect(buy.ruleName).not.toMatch(/Sell side/);
  });

  it('the approval rule dialog has a side', async () => {
    const user = userEvent.setup();
    renderApp('/settings/approval-rules', USER.pet);
    await user.click(await screen.findByRole('button', { name: /New rule|Add rule/ }));
    const dialog = await screen.findByRole('dialog', { name: 'New approval rule' });
    expect(within(dialog).getByLabelText(/Side/)).toBeInTheDocument();
    expect(router.pathname).toBe('/settings/approval-rules');
  });
});
