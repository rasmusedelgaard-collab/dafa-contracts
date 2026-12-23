// December 2026: customers and customer contracts (contract type side, ERP customer number, spend vs revenue).
import { describe, expect, it, vi } from 'vitest';
import { cleanup, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { createMockApi } from '../api/mock/mockApi';
import { USER } from '../api/mock/seed';
import { renderApp, renderWith, router, TODAY, urlParams } from '../test/renderApp';
import { paramsFromView, queryFromParams } from '../lib/views';

describe('customer contracts', () => {
  it('the register filters by side and lists only sell-side contracts', async () => {
    const api = renderApp('/contracts?side=Sell');
    const sell = new Set(api.db.contractTypes.filter((t) => t.side === 'Sell').map((t) => t.id));
    const expected = api.db.contracts.filter((c) => sell.has(c.typeId) && c.status === 'Active');
    expect(expected.length).toBeGreaterThan(0);
    for (const c of expected) expect((await screen.findAllByText(c.title)).length).toBeGreaterThan(0);
    expect(screen.queryByText('Raw material supply – rubber compounds')).not.toBeInTheDocument();
    expect(screen.getByRole('combobox', { name: 'Document category' })).toHaveValue('Sell');
    // The category narrows the type filter to its own types.
    const typeChip = screen.getByRole('combobox', { name: 'Type' });
    const offered = within(typeChip).getAllByRole('option').map((o) => o.textContent);
    expect(offered).toContain('Customer bonus & price agreement');
    expect(offered).not.toContain('NDA');
  });

  it('choosing a category drops a chosen type from another category', async () => {
    const user = userEvent.setup();
    const api = renderApp('/contracts');
    const nda = api.db.contractTypes.find((t) => t.name === 'NDA')!;
    await user.selectOptions(await screen.findByRole('combobox', { name: 'Type' }), nda.id);
    await waitFor(() => expect(urlParams().getAll('type')).toEqual([nda.id]));
    await user.selectOptions(screen.getByRole('combobox', { name: 'Document category' }), 'Neutral');
    await waitFor(() => expect(urlParams().get('side')).toBe('Neutral'));
    expect(urlParams().getAll('type')).toEqual([nda.id]);
    await user.selectOptions(screen.getByRole('combobox', { name: 'Document category' }), 'Sell');
    await waitFor(() => expect(urlParams().get('side')).toBe('Sell'));
    expect(urlParams().getAll('type')).toEqual([]);
  });

  it('search filters by contract category and narrows its type list', async () => {
    const user = userEvent.setup();
    const api = renderApp('/search?q=Bauprofi');
    const spy = vi.spyOn(api, 'searchFull');
    await user.selectOptions(await screen.findByRole('combobox', { name: 'Document category' }), 'Buy');
    await waitFor(() => expect(spy).toHaveBeenLastCalledWith(expect.objectContaining({ side: 'Buy' })));
    const offered = within(screen.getByRole('combobox', { name: 'Type' })).getAllByRole('option').map((o) => o.textContent);
    expect(offered).not.toContain('Customer bonus & price agreement');
    expect((await api.searchFull({ q: 'Bauprofi', side: 'Buy' })).contracts.total).toBe(0);
    expect((await api.searchFull({ q: 'Bauprofi', side: 'Sell' })).contracts.total).toBeGreaterThan(0);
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
    const list = await screen.findByRole('list', { name: 'Document types' });
    const nda = within(list).getByText('NDA').closest('li')!;
    expect(within(nda as HTMLElement).getByText('Other')).toBeInTheDocument();
    // The list can be shown by category.
    await user.click(within(screen.getByRole('group', { name: 'Document category' })).getByRole('button', { name: /^Customer \(/ }));
    expect(within(list).queryByText('NDA')).not.toBeInTheDocument();
    expect(within(list).getByText('Customer bonus & price agreement')).toBeInTheDocument();
    await user.click(within(screen.getByRole('group', { name: 'Document category' })).getByRole('button', { name: /^All \(/ }));
    await user.click(within(screen.getByRole('list', { name: 'Document types' })).getByRole('button', { name: 'Edit NDA' }));
    const dialog = await screen.findByRole('dialog', { name: 'Edit document type' });
    await user.selectOptions(within(dialog).getByLabelText('Document category'), 'Sell');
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
    expect(sell.ruleName).toBe('Customers under DKK 5m');
    const big = await api.previewApproval({ entityId, typeId: sellType.id, departmentId: sales, value: 6_000_000 });
    expect(big.ruleName).toBe('Customers DKK 5m and over');
    const buy = await api.previewApproval({ entityId, typeId: buyType.id, departmentId: sales, value: 100_000 });
    expect(buy.ruleName).not.toMatch(/^Customers/);
  });

  it('the approval rule dialog has a contract category that narrows the types', async () => {
    const user = userEvent.setup();
    renderApp('/settings/approval-rules', USER.pet);
    await user.click(await screen.findByRole('button', { name: /New rule|Add rule/ }));
    const dialog = await screen.findByRole('dialog', { name: 'New approval rule' });
    await user.selectOptions(within(dialog).getByLabelText(/Document category/), 'Sell');
    const types = within(within(dialog).getByLabelText(/Document type/)).getAllByRole('option').map((o) => o.textContent);
    expect(types).toContain('Customer bonus & price agreement');
    expect(types).not.toContain('NDA');
    expect(router.pathname).toBe('/settings/approval-rules');
  });

  it('New contract: the contract category narrows the types and follows the chosen type', async () => {
    const user = userEvent.setup();
    renderApp('/contracts/new', USER.jon);
    await user.click(await screen.findByRole('button', { name: 'Continue without a file' }));
    const category = await screen.findByLabelText(/Document category/);
    const type = screen.getByLabelText('Document type');
    const options = () => within(type).getAllByRole('option').map((o) => o.textContent);
    expect(options()).toContain('NDA');
    await user.selectOptions(category, 'Sell');
    expect(options()).toContain('Customer bonus & price agreement');
    expect(options()).not.toContain('NDA');
    await user.selectOptions(type, within(type).getByRole('option', { name: 'Customer bonus & price agreement' }));
    expect(category).toHaveValue('Sell');
    // Another category clears a type that is not in it.
    await user.selectOptions(category, 'Buy');
    expect(type).toHaveValue('');
  });

  it('a type that is no longer offered stays in the filters, marked, but cannot be chosen for a new document', async () => {
    const user = userEvent.setup();
    const names = (el: HTMLElement) => within(el).getAllByRole('option').map((o) => o.textContent);
    const api = createMockApi({ today: TODAY, userId: USER.jon });
    api.db.contractTypes.push({ id: 'old', name: 'Lease and property', isActive: false, side: 'Buy' });
    renderWith(api, '/contracts');
    expect(names(await screen.findByRole('combobox', { name: 'Type' }))).toContain('Lease and property (inactive)');
    cleanup();
    renderWith(api, '/contracts/new');
    await user.click(await screen.findByRole('button', { name: 'Continue without a file' }));
    expect(names(await screen.findByLabelText('Document type'))).not.toContain('Lease and property');
  });

  it('a saved view keeps the contract category', () => {
    const query = queryFromParams(new URLSearchParams('side=Sell'));
    expect(query).toMatchObject({ side: 'Sell' });
    expect(paramsFromView({ id: 'v1', query, columns: ['contract', 'side'] }).get('side')).toBe('Sell');
  });
});
