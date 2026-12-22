import { describe, expect, it } from 'vitest';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { MemoryRouter } from 'react-router-dom';
import { App } from '../App';
import { ApiProvider } from '../app/context';
import { createMockApi, type MockApi } from '../api/mock/mockApi';
import { USER } from '../api/mock/seed';
import { ToastProvider } from '../components';

const TODAY = '2026-11-22';

function renderApp(path: string, userId = USER.ras): MockApi {
  const api = createMockApi({ today: TODAY, userId });
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <ApiProvider api={api}>
        <ToastProvider>
          <MemoryRouter initialEntries={[path]}>
            <App />
          </MemoryRouter>
        </ToastProvider>
      </ApiProvider>
    </QueryClientProvider>,
  );
  return api;
}

describe('December 2026: tasks and obligations (mock API)', () => {
  it('lists my open items by due date, with counts, search and scopes', async () => {
    const api = createMockApi({ today: TODAY, userId: USER.ras });
    const mine = await api.getObligationList({});
    expect(mine.items.every((i) => i.responsibleName === 'Rasmus Holm' && i.status === 'Open')).toBe(true);
    const dues = mine.items.map((i) => i.dueDate ?? '9999');
    expect([...dues].sort()).toEqual(dues);
    expect(mine.counts.done).toBe(1);
    const all = await api.getObligationList({ scope: 'all', status: 'all' });
    expect(all.total).toBeGreaterThan(mine.total);
    const search = await api.getObligationList({ scope: 'all', q: 'certificates' });
    expect(search.items.map((i) => i.description)).toEqual(['Renew product certificates']);
    const overdue = await api.getObligationList({ scope: 'all', status: 'overdue' });
    expect(overdue.items.map((i) => i.description)).toEqual(['Report consumption for the green certificate']);
  });

  it('keeps a completion history with notes, and bulk actions are all or nothing', async () => {
    const api = createMockApi({ today: TODAY, userId: USER.ras });
    const [first, second] = (await api.getObligationList({})).items;
    await api.completeObligation(first!.id, '  Sent to the bank  ');
    const history = await api.getObligationHistory(first!.id);
    expect(history).toHaveLength(1);
    expect(history[0]).toMatchObject({ note: 'Sent to the bank', completedByName: 'Rasmus Holm' });
    const after = (await api.getObligationList({ status: 'all' })).items.find((i) => i.id === first!.id)!;
    expect(after.lastNote).toBe('Sent to the bank');

    const done = (await api.getObligationList({ status: 'done' })).items[0]!;
    await expect(api.completeObligations([second!.id, done.id])).rejects.toMatchObject({ status: 409 });
    expect(await api.getObligationHistory(second!.id)).toHaveLength(0);
    expect((await api.completeObligations([second!.id], 'ok')).updated).toBe(1);
  });

  it('lets only administrators and document owners change the responsible person in bulk', async () => {
    // Thomas owns "Freight framework – Nordics"; Rasmus is only its delegate.
    const asRasmus = createMockApi({ today: TODAY, userId: USER.ras });
    const freight = (await asRasmus.getObligationList({ scope: 'all' })).items.find((i) => i.contractTitle === 'Freight framework – Nordics')!;
    expect(freight.canReassign).toBe(false);
    await expect(asRasmus.reassignObligations([freight.id], USER.ras)).rejects.toMatchObject({ status: 403 });

    const asAdmin = createMockApi({ today: TODAY, userId: USER.pet });
    const row = (await asAdmin.getObligationList({ scope: 'all' })).items.find((i) => i.id === freight.id)!;
    expect(row.canReassign).toBe(true);
    expect((await asAdmin.reassignObligations([freight.id], USER.ras)).updated).toBe(1);
  });

  it('counts my open items for the start page', async () => {
    const api = createMockApi({ today: TODAY, userId: USER.ras });
    const home = await api.getHome();
    const list = await api.getObligationList({});
    expect(home.myObligations).toMatchObject({ open: list.counts.open, overdue: list.counts.overdue, due30: list.counts.due30, noDueDate: list.counts.noDueDate });
  });
});

describe('December 2026: tasks and obligations (screens)', () => {
  it('shows the start page card and the Tasks and obligations filter', async () => {
    const user = userEvent.setup();
    renderApp('/');
    const card = await screen.findByLabelText('My tasks and obligations');
    expect(within(card).getByRole('link', { name: 'See all' })).toHaveAttribute('href', '/tasks');
    expect(await within(card).findByRole('link', { name: /^Due in 30 days: \d+$/ })).toHaveAttribute('href', '/tasks?status=due30');
    await user.click(screen.getByRole('button', { name: /^Tasks and obligations/, pressed: false }));
    expect(screen.getByRole('button', { name: 'Mark done: Send the renewal questionnaire to the broker' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Review:/ })).not.toBeInTheDocument();
  });

  it('opens the page from the menu, filters, and marks an item done with a note', async () => {
    const user = userEvent.setup();
    renderApp('/');
    await user.click((await screen.findAllByRole('link', { name: /Tasks and obligations/ }))[0]!);
    expect(await screen.findByRole('heading', { name: 'Tasks and obligations' })).toBeInTheDocument();
    const table = await screen.findByRole('table', { name: 'Tasks and obligations' });
    expect(within(table).getByText('Send the renewal questionnaire to the broker')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'All I can see' }));
    await user.type(screen.getByRole('searchbox', { name: 'Search tasks and obligations' }), 'green certificate');
    await waitFor(() => expect(within(screen.getByRole('table', { name: 'Tasks and obligations' })).getAllByRole('row')).toHaveLength(2));

    await user.clear(screen.getByRole('searchbox', { name: 'Search tasks and obligations' }));
    await user.click(screen.getByRole('button', { name: 'Mine' }));
    await user.click(await screen.findByRole('button', { name: 'Mark done: Send the renewal questionnaire to the broker' }));
    const dialog = await screen.findByRole('dialog', { name: 'Mark as done' });
    await user.type(within(dialog).getByRole('textbox', { name: /Note/ }), 'Questionnaire sent');
    await user.click(within(dialog).getByRole('button', { name: 'Mark done' }));
    expect(await screen.findByText(/Marked as done/)).toBeInTheDocument();
    // It repeats every year, so it stays open with the next due date and shows the note.
    expect(await screen.findByText('Last note: Questionnaire sent')).toBeInTheDocument();
  });

  it('marks several done at once from the selection bar', async () => {
    const user = userEvent.setup();
    renderApp('/tasks');
    await screen.findByRole('table', { name: 'Tasks and obligations' });
    await user.click(screen.getByRole('checkbox', { name: 'Select all on this page' }));
    const bar = screen.getByRole('region', { name: 'Selected tasks and obligations' });
    await user.click(within(bar).getByRole('button', { name: 'Mark done' }));
    const dialog = await screen.findByRole('dialog', { name: /^Mark \d+ as done$/ });
    await user.click(within(dialog).getByRole('button', { name: 'Mark done' }));
    expect(await screen.findByText(/items? marked as done/)).toBeInTheDocument();
  });
});
