import { describe, expect, it } from 'vitest';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { createMockApi } from '../api/mock/mockApi';
import { USER } from '../api/mock/seed';
import { levelOf } from '../lib/dataControl';
import { renderApp, renderWith, TODAY, urlParams } from '../test/renderApp';

const tiles = () => screen.findByRole('group', { name: 'Documents by what they call for' });
const active = () => screen.queryByRole('region', { name: 'Active filters' });
const listTitle = (n: number) => screen.findByRole('heading', { level: 2, name: n === 1 ? '1 document' : `${n} documents` });

/** One active supplier document with short payment terms. */
function withPallets() {
  const api = createMockApi({ today: TODAY, userId: USER.pet });
  const c = api.db.contracts.find((x) => x.title === 'Pallet supply agreement')!;
  c.status = 'Active';
  c.paymentTerms = 'Net 30 days';
  c.deviations = [{ severity: 'None', text: 'Payment terms: Net 30 days', standard: 'At least 14 days', field: 'paymentTerms', result: 'Within', value: 'Net 30 days' }];
  return { api, c };
}

describe('Manage > Data control', () => {
  it('is in the menu for an administrator and counts every document', async () => {
    const user = userEvent.setup();
    const api = renderApp('/', USER.pet);
    await user.click(within(await screen.findByRole('navigation', { name: 'Main' })).getByRole('link', { name: 'Data control' }));
    const items = (await api.admin.getDataControl()).items;
    expect(items).toHaveLength(api.db.contracts.length);
    const differ = items.filter((i) => ['high', 'medium'].includes(levelOf(i))).length;
    expect(await screen.findByRole('heading', { name: `${differ} of ${items.length} documents differ from the DAFA standard` })).toBeInTheDocument();
    expect(await listTitle(items.length)).toBeInTheDocument();
  });

  it('is closed for everyone else, in the menu, on the page and in the API', async () => {
    const api = renderApp('/data-control', USER.ras);
    expect(await screen.findByText('You do not have access to Data control')).toBeInTheDocument();
    expect(within(screen.getByRole('navigation', { name: 'Main' })).queryByRole('link', { name: 'Data control' })).not.toBeInTheDocument();
    await expect(api.admin.getDataControl()).rejects.toMatchObject({ status: 403 });
    await expect(api.admin.exportDataControl([])).rejects.toMatchObject({ status: 403 });
    await expect(api.admin.askOwnerToFollowUp(api.db.contracts[0]!.id, { dueDate: TODAY })).rejects.toMatchObject({ status: 403 });
  });

  it('filters from every picture together, and clears them with one button', async () => {
    const user = userEvent.setup();
    const api = renderApp('/data-control', USER.pet);
    const items = (await api.admin.getDataControl()).items;
    const short = items.filter((i) => i.checks.some((c) => c.field === 'paymentTerms' && c.result === 'Outside'));
    await tiles();
    expect(active()).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: `Payment terms: ${short.length} documents, high deviation` }));
    await listTitle(short.length);
    await user.click(within(await tiles()).getByRole('button', { name: /Review/ }));
    expect(await screen.findByText('No documents match these filters')).toBeInTheDocument();
    // Removing one filter keeps the other.
    await user.click(screen.getByRole('button', { name: 'Remove filter Review' }));
    await listTitle(short.length);
    await user.click(within(active()!).getByRole('button', { name: 'Clear filter' }));
    await listTitle(items.length);
    expect(active()).not.toBeInTheDocument();
    expect([...urlParams().keys()]).toEqual([]);
  });

  it('clears a search that is still in the box', async () => {
    const user = userEvent.setup();
    renderApp('/data-control', USER.pet);
    await tiles();
    const box = screen.getByRole('searchbox', { name: 'Search documents' });
    await user.type(box, 'pallet');
    await user.click(await screen.findByRole('button', { name: 'Clear filter' }));
    expect(box).toHaveValue('');
    await waitFor(() => expect(active()).not.toBeInTheDocument());
  });

  it('shows what differs in plain words, and what was different when submitted', async () => {
    const user = userEvent.setup();
    const { api, c } = withPallets();
    renderWith(api, '/data-control?q=Pallet');
    const head = await screen.findByRole('button', { name: /^Pallet supply agreement/ });
    await user.click(head);
    expect(head).toHaveAttribute('aria-expanded', 'true');
    expect(screen.getByText(/Payment terms: 30 days shorter than the standard/)).toBeInTheDocument();
    expect(screen.getByRole('img', { name: 'Registered: Net 30 days. Standard: At least 60 days' })).toBeInTheDocument();
    expect(screen.getByText('When submitted: within the standard, standard then: at least 14 days')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Open document' })).toHaveAttribute('href', `/contracts/${c.id}`);
  });

  it('asks the owner to follow up: a task and a notification, once at a time', async () => {
    const user = userEvent.setup();
    const { api, c } = withPallets();
    const owner = api.db.users.find((u) => u.id === c.ownerId)!;
    renderWith(api, `/data-control?q=Pallet&sel=${c.id}`);
    await user.click(await screen.findByRole('button', { name: `Ask ${owner.name} to follow up` }));
    const dialog = screen.getByRole('dialog');
    await user.type(within(dialog).getByRole('textbox', { name: /Message/ }), 'Raise it at renewal');
    await user.click(within(dialog).getByRole('button', { name: 'Send request' }));
    expect(await screen.findByText(new RegExp(`^${owner.name} was asked to follow up by`))).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: `Ask ${owner.name} to follow up` })).not.toBeInTheDocument();
    const task = api.db.obligations.find((o) => o.fromDataControl)!;
    expect(task).toMatchObject({ contractId: c.id, responsibleId: owner.id, status: 'Open' });
    expect(task.description).toContain('Payment terms: Net 30 days (standard: At least 60 days)');
    expect(task.description).toContain('Raise it at renewal');
    expect(api.db.notifications.some((n) => n.userId === owner.id && n.event === 'FollowUpRequested' && n.contractId === c.id)).toBe(true);
    await expect(api.admin.askOwnerToFollowUp(c.id, { dueDate: task.dueDate! })).rejects.toMatchObject({ status: 409 });

    await api.completeObligation(task.id, 'Supplier refused');
    expect((await api.admin.getDataControl()).items.find((i) => i.id === c.id)!.followUp).toMatchObject({ done: true, note: 'Supplier refused' });
  });

  it('exports the documents on the page, and a changed rule changes the result', async () => {
    const api = createMockApi({ today: TODAY, userId: USER.pet });
    const short = async () => (await api.admin.getDataControl()).items.filter((i) => i.checks.some((c) => c.field === 'paymentTerms' && c.result === 'Outside'));
    const before = await short();
    const text = await (await api.admin.exportDataControl([before[0]!.id])).blob.text();
    expect(text.trim().split('\r\n')).toHaveLength(2);
    expect(text).toContain('Outside (High)');
    api.db.standardRules!.find((r) => r.field === 'paymentTerms' && r.side === 'Buy')!.minValue = 365;
    expect((await short()).length).toBeGreaterThan(before.length);
  });
});
