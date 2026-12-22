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
import { REGISTER_COLUMNS } from '../api/types';
import { renderApp as renderWithProbe, urlParams } from '../test/renderApp';

function renderApp(path: string, userId = USER.ras): MockApi {
  const api = createMockApi({ today: '2026-11-22', userId });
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

describe('app shell', () => {
  it('shows the Work and Manage navigation for group management, without Settings', async () => {
    renderApp('/');
    const nav = await screen.findByRole('navigation', { name: 'Main' });
    expect(within(nav).getByRole('link', { name: /My work/ })).toHaveAttribute('aria-current', 'page');
    expect(within(nav).getByRole('link', { name: 'Overview' })).toBeInTheDocument();
    expect(within(nav).queryByRole('link', { name: 'Settings' })).not.toBeInTheDocument();
  });

  it('gives a reader Overview (release 3: scoped to their access) but not Settings or New contract', async () => {
    renderApp('/', USER.emm);
    const nav = await screen.findByRole('navigation', { name: 'Main' });
    expect(within(nav).getByRole('link', { name: 'Overview' })).toBeInTheDocument();
    expect(within(nav).queryByRole('link', { name: 'Settings' })).not.toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'New document' })).not.toBeInTheDocument();
  });

});

describe('Home', () => {
  it('lists the tasks and completes an obligation from the list', async () => {
    const user = userEvent.setup();
    renderApp('/');
    expect(await screen.findByText('2 decisions need you')).toBeInTheDocument();
    const done = await screen.findByRole('button', { name: 'Mark done: Send the renewal questionnaire to the broker' });
    await user.click(done);
    // December 2026: "Mark done" asks for an optional note first.
    const dialog = await screen.findByRole('dialog', { name: 'Mark as done' });
    await user.type(within(dialog).getByRole('textbox', { name: /Note/ }), 'Sent to the broker');
    await user.click(within(dialog).getByRole('button', { name: 'Mark done' }));
    expect(await screen.findByText(/Marked as done/)).toBeInTheDocument();
    await waitFor(() => expect(screen.queryByText('Due in 11 days')).not.toBeInTheDocument());
  });

  it('filters the task list to approvals', async () => {
    const user = userEvent.setup();
    renderApp('/');
    await screen.findByText('Group insurance programme');
    await user.click(screen.getByRole('button', { name: 'Approvals', pressed: false }));
    // (The Watching card on the side may still list it.)
    expect(screen.queryAllByText('Group insurance programme').filter((el) => !el.closest('.watch-row'))).toHaveLength(0);
    expect(screen.getByRole('button', { name: 'Review: ERP software subscription' })).toBeInTheDocument();
  });
});

describe('Contracts register', () => {
  it('shows only what the user may see and filters by view', async () => {
    const user = userEvent.setup();
    renderApp('/contracts', USER.emm);
    expect(await screen.findByText('2 documents you can see, across 1 legal entity')).toBeInTheDocument();
    const table = await screen.findByRole('table', { name: 'Documents' });
    expect(within(table).getAllByRole('row')).toHaveLength(3);
    await user.click(screen.getByRole('button', { name: 'In approval' }));
    expect(await screen.findByText('No documents match these filters')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Clear filters' }));
    expect(await screen.findByRole('table', { name: 'Documents' })).toBeInTheDocument();
  });

  it('reads view and search from the URL; the quick look opens beneath a clicked row', async () => {
    const user = userEvent.setup();
    renderApp('/contracts?view=due90&q=insurance');
    const table = await screen.findByRole('table', { name: 'Documents' });
    expect(within(table).getAllByRole('row')).toHaveLength(2);
    expect(screen.queryByRole('region', { name: /^Quick look/ })).not.toBeInTheDocument();
    await user.click(within(table).getByText('Group insurance programme'));
    const quick = screen.getByRole('region', { name: 'Quick look: Group insurance programme' });
    expect(within(quick).getByRole('heading', { name: 'Group insurance programme' })).toBeInTheDocument();
    expect(within(quick).getByText('27')).toBeInTheDocument();
    expect(await within(quick).findByText('Auto, 12 months')).toBeInTheDocument();
    expect(within(quick).getByRole('link', { name: 'Open document' })).toHaveAttribute('href', expect.stringMatching(/^\/contracts\/.+/));
  });
});

describe('Contracts register: quick look beneath the row', () => {
  const rowOf = (table: HTMLElement, title: string) => within(table).getByText(title, { selector: '.cell-title__btn' }).closest('tr') as HTMLTableRowElement;
  const quickLooks = () => screen.queryAllByRole('region', { name: /^Quick look/ });

  it('has nothing open at first', async () => {
    renderWithProbe('/contracts');
    const table = await screen.findByRole('table', { name: 'Documents' });
    expect(within(table).getAllByRole('row').length).toBeGreaterThan(2);
    expect(quickLooks()).toHaveLength(0);
    expect(table.querySelector('.table__detail')).toBeNull();
    for (const b of within(table).getAllByRole('button', { name: /^Preview / })) expect(b).toHaveAttribute('aria-expanded', 'false');
    expect(screen.queryByRole('complementary', { name: 'Quick look' })).not.toBeInTheDocument();
  });

  it('opens beneath the clicked row, closes on a second click, and moves to another row', async () => {
    const user = userEvent.setup();
    renderWithProbe('/contracts?q=supply');
    const table = await screen.findByRole('table', { name: 'Documents' });
    const titles = within(table).getAllByRole('button', { name: /^Preview / }).map((b) => b.textContent ?? '');
    expect(titles.length).toBeGreaterThan(1);
    const [first, second] = titles as [string, string];

    // A click anywhere on the row (here its status cell) opens the quick look directly beneath it.
    const row1 = rowOf(table, first);
    await user.click(row1.cells[row1.cells.length - 1] as HTMLElement);
    const quick = screen.getByRole('region', { name: `Quick look: ${first}` });
    expect(row1.nextElementSibling).toContainElement(quick);
    expect(within(row1).getByRole('button', { name: `Preview ${first}` })).toHaveAttribute('aria-expanded', 'true');
    expect(within(row1).getByRole('button', { name: `Preview ${first}` })).toHaveAttribute('aria-controls', row1.nextElementSibling?.id);
    expect(urlParams().get('sel')).toBeTruthy();

    // A second click on the same row closes it and removes `sel`.
    await user.click(row1.cells[row1.cells.length - 1] as HTMLElement);
    expect(quickLooks()).toHaveLength(0);
    expect(urlParams().has('sel')).toBe(false);

    // Another row: one open at a time.
    await user.click(row1.cells[row1.cells.length - 1] as HTMLElement);
    const row2 = rowOf(table, second);
    await user.click(within(row2).getByRole('button', { name: `Preview ${second}` }));
    expect(quickLooks()).toHaveLength(1);
    expect(row2.nextElementSibling).toContainElement(screen.getByRole('region', { name: `Quick look: ${second}` }));
    expect(within(row1).getByRole('button', { name: `Preview ${first}` })).toHaveAttribute('aria-expanded', 'false');
  });

  it('works from the keyboard: Enter opens, Escape closes and keeps focus on the title', async () => {
    const user = userEvent.setup();
    renderWithProbe('/contracts?q=supply');
    const table = await screen.findByRole('table', { name: 'Documents' });
    const button = within(table).getAllByRole('button', { name: /^Preview / })[0] as HTMLElement;
    button.focus();
    await user.keyboard('{Enter}');
    expect(button).toHaveAttribute('aria-expanded', 'true');
    expect(quickLooks()).toHaveLength(1);
    // Escape from inside the quick look closes it too.
    within(quickLooks()[0] as HTMLElement).getByRole('link', { name: 'Open document' }).focus();
    await user.keyboard('{Escape}');
    expect(quickLooks()).toHaveLength(0);
    expect(button).toHaveFocus();
    await user.keyboard(' ');
    expect(quickLooks()).toHaveLength(1);
    await user.keyboard('{Escape}');
    expect(quickLooks()).toHaveLength(0);
  });

  it('a checkbox click selects the row without opening the quick look', async () => {
    const user = userEvent.setup();
    renderWithProbe('/contracts');
    const table = await screen.findByRole('table', { name: 'Documents' });
    const box = within(table).getAllByRole('checkbox', { name: /^Select (?!all)/ })[0] as HTMLElement;
    await user.click(box);
    expect(box).toBeChecked();
    expect(quickLooks()).toHaveLength(0);
    expect(urlParams().has('sel')).toBe(false);
  });

  it('opens from `sel` in the URL (back and refresh keep it)', async () => {
    const api = createMockApi({ today: '2026-11-22' });
    const c = api.db.contracts.find((x) => x.title === 'Group insurance programme')!;
    renderWithProbe(`/contracts?sel=${c.id}`);
    expect(await screen.findByRole('region', { name: 'Quick look: Group insurance programme' })).toBeInTheDocument();
  });

  it('with every column chosen, shows every header inside a frame that scrolls sideways', async () => {
    // jsdom does no layout: give the table frame a width, as a 1440 px screen would.
    const width = Object.getOwnPropertyDescriptor(HTMLElement.prototype, 'clientWidth');
    Object.defineProperty(HTMLElement.prototype, 'clientWidth', { configurable: true, get(this: HTMLElement) { return this.classList.contains('table-wrap') ? 1170 : 0; } });
    try {
      const cols = [...REGISTER_COLUMNS, 'cf.erpVendorNo', 'cf.riskLevel'];
      renderWithProbe(`/contracts?cols=${cols.join(',')}`);
      const frame = await screen.findByRole('region', { name: 'Documents (scrolls sideways)' });
      expect(frame).toHaveAttribute('tabindex', '0');
      const table = within(frame).getByRole('table', { name: 'Documents' });
      const headers = within(table).getAllByRole('columnheader');
      // The checkbox column plus every chosen column.
      expect(headers).toHaveLength(cols.length + 1);
      expect(headers.map((h) => h.textContent?.trim())).toEqual(expect.arrayContaining(['Document', 'Document no.', 'Counterparty', 'Delegate', 'Responsible', 'Change of control', 'ERP vendor no.', 'Risk level']));
      // Every column keeps its minimum width, so the table is wider than its frame.
      expect(parseFloat(table.style.width)).toBeGreaterThan(1170);
      for (const col of table.querySelectorAll('col')) expect(parseFloat((col as HTMLElement).style.width)).toBeGreaterThanOrEqual(44);
    } finally {
      if (width) Object.defineProperty(HTMLElement.prototype, 'clientWidth', width);
    }
  });

  it('with the default columns the table fits its frame and does not scroll', async () => {
    const width = Object.getOwnPropertyDescriptor(HTMLElement.prototype, 'clientWidth');
    Object.defineProperty(HTMLElement.prototype, 'clientWidth', { configurable: true, get(this: HTMLElement) { return this.classList.contains('table-wrap') ? 1170 : 0; } });
    try {
      renderWithProbe('/contracts');
      const table = await screen.findByRole('table', { name: 'Documents' });
      await waitFor(() => expect(table.style.width).toBe('1170px'));
      expect(screen.queryByRole('region', { name: 'Documents (scrolls sideways)' })).not.toBeInTheDocument();
    } finally {
      if (width) Object.defineProperty(HTMLElement.prototype, 'clientWidth', width);
    }
  });
});

describe('Contract record', () => {
  it('says so when the user has no access', async () => {
    // Seeded ids are deterministic, so a second mock instance gives the same id.
    const api = createMockApi({ today: '2026-11-22' });
    const erp = api.db.contracts.find((c) => c.title === 'ERP software subscription')!;
    renderApp(`/contracts/${erp.id}`, USER.emm);
    expect(await screen.findByText('This document is not available')).toBeInTheDocument();
  });

  it('lets a person on the contract record the renewal decision', async () => {
    const user = userEvent.setup();
    const api = createMockApi({ today: '2026-11-22', userId: USER.met });
    const id = api.db.contracts.find((c) => c.title === 'Raw material supply – rubber compounds')!.id;
    renderApp(`/contracts/${id}`, USER.met);
    await user.click(await screen.findByRole('button', { name: 'Give notice' }));
    const dialog = await screen.findByRole('dialog', { name: 'Decide on renewal' });
    await waitFor(() => expect(within(dialog).getByRole('radio', { name: /Give notice/ })).toBeChecked());
    await user.click(within(dialog).getByRole('button', { name: 'Save decision' }));
    expect(await within(dialog).findByText('Add a comment that explains why the contract ends')).toBeInTheDocument();
    await user.type(within(dialog).getByRole('textbox', { name: /Comment/ }), 'Moving volume');
    await user.click(within(dialog).getByRole('button', { name: 'Save decision' }));
    expect(await screen.findByText('Notice given', { selector: '.pill' })).toBeInTheDocument();
  });
});

describe('New document', () => {
  it('blocks the details step until the required fields are filled', async () => {
    const user = userEvent.setup();
    renderApp('/contracts/new', USER.jon);
    await user.click(await screen.findByRole('button', { name: 'Continue without a file' }));
    await user.click(screen.getAllByRole('button', { name: 'Continue' })[0]!);
    expect(await screen.findByText('Enter a title')).toBeInTheDocument();
    expect(screen.getByText('Choose whether there is a change-of-control clause')).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'Title' })).toHaveAttribute('aria-invalid', 'true');
    expect(screen.queryByRole('heading', { name: 'Links, tasks and obligations' })).not.toBeInTheDocument();
  });

  it('turns an upload into suggestions that are accepted one by one or all at once', async () => {
    const user = userEvent.setup();
    renderApp('/contracts/new', USER.tho);
    await screen.findByRole('heading', { name: 'New document' });
    const input = document.querySelector<HTMLInputElement>('input[type="file"]')!;
    await user.upload(input, new File([new Uint8Array(300_000)], 'Freight agreement ScanFreight – draft.pdf', { type: 'application/pdf' }));
    expect(await screen.findByLabelText('Counterparty')).toHaveValue('ScanFreight Logistics A/S');
    const before = screen.getAllByText('Suggested').length;
    await user.click(screen.getByRole('button', { name: 'Accept suggestion for Counterparty' }));
    expect(screen.getAllByText('Suggested')).toHaveLength(before - 1);
    expect(screen.getAllByText('Accepted')).toHaveLength(1);
    await user.click(screen.getByRole('button', { name: 'Accept all suggestions' }));
    expect(screen.queryByText('Suggested')).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'All suggestions handled' })).toBeDisabled();
  });

  it('marks a date that can be read two ways, and Accept all leaves it for the user to check', async () => {
    const user = userEvent.setup();
    renderApp('/contracts/new', USER.tho);
    await screen.findByRole('heading', { name: 'New document' });
    const input = document.querySelector<HTMLInputElement>('input[type="file"]')!;
    await user.upload(input, new File([new Uint8Array(300_000)], 'Freight agreement ScanFreight 03-04-2026.pdf', { type: 'application/pdf' }));
    expect(await screen.findByText('Check')).toBeInTheDocument();
    expect(screen.getByText('Check this date: it can be read as day/month or month/day.')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Accept all suggestions' }));
    expect(screen.getByText('Check')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Check the marked fields' })).toBeDisabled();
    await user.click(screen.getByRole('button', { name: 'Accept suggestion for Start date' }));
    expect(screen.queryByText('Check')).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'All suggestions handled' })).toBeDisabled();
  });
});
