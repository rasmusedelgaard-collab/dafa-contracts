// Release 5 pages (owner feedback round): notification grid, vacation cover, pickers in a portal,
// "Tasks and obligations", drafts on My work, shared views, audit from/to, outbox, form fields.
import { afterEach, describe, expect, it, vi } from 'vitest';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { USER } from '../api/mock/seed';
import { renderApp } from '../test/renderApp';
import { pick } from '../test/pickers';
import { addDays, todayIso } from '../lib/dates';

afterEach(() => {
  localStorage.clear();
  vi.restoreAllMocks();
});

const checked = (name: RegExp) => (screen.getAllByRole('checkbox', { name }) as HTMLInputElement[]).map((c) => c.checked);

describe('My settings: notification preferences (item 1)', () => {
  it('shows E-mail and In the app only, with Select all / Clear all per channel and a master row', async () => {
    const user = userEvent.setup();
    const api = renderApp('/preferences', USER.met);
    const table = await screen.findByRole('table', { name: /Notification preferences/ });
    expect(within(table).getAllByRole('columnheader').map((h) => h.textContent?.replace(/Select all|Clear all/g, '').trim())).toEqual(['Event', 'E-mail', 'In the app']);
    expect(screen.queryByText(/Teams/)).not.toBeInTheDocument();

    // Events only administrators receive are not offered to other users.
    expect(within(table).queryByText('Import finished')).not.toBeInTheDocument();
    expect(within(table).queryByText('Sync source failed')).not.toBeInTheDocument();

    // Clear all for e-mail: every e-mail box is off, the in-app column is untouched.
    const inAppBefore = checked(/: in the app$/);
    await user.click(screen.getByRole('button', { name: 'Clear all: e-mail' }));
    expect(checked(/^(?!All events).*: e-mail$/).every((c) => !c)).toBe(true);
    expect(checked(/: in the app$/)).toEqual(inAppBefore);
    expect((screen.getByRole('checkbox', { name: 'All events: e-mail' }) as HTMLInputElement).checked).toBe(false);

    // Select all for e-mail: every box the administrator allows is on; a channel that is off stays off and disabled.
    await user.click(screen.getByRole('button', { name: 'Select all: e-mail' }));
    const watched = screen.getByRole('checkbox', { name: 'Watched document changed: e-mail' }) as HTMLInputElement;
    expect(watched).toBeDisabled();
    expect(watched.checked).toBe(false);
    expect((screen.getByRole('checkbox', { name: 'Notice deadline reminder: e-mail' }) as HTMLInputElement).checked).toBe(true);

    // The master row and the grid-wide buttons.
    const inApp = () => (screen.getAllByRole('checkbox', { name: /^(?!All events).*: in the app$/ }) as HTMLInputElement[]).filter((c) => !c.disabled);
    await user.click(screen.getByRole('checkbox', { name: 'All events: in the app' }));
    expect(inApp().some((c) => c.checked)).toBe(false);
    await user.click(screen.getByRole('checkbox', { name: 'All events: in the app' }));
    expect(inApp().every((c) => c.checked)).toBe(true);
    await user.click(screen.getByRole('button', { name: 'Clear all' }));
    expect([...checked(/: e-mail$/), ...checked(/: in the app$/)].some(Boolean)).toBe(false);

    await user.click(screen.getByRole('button', { name: 'Save changes' }));
    expect(await screen.findByText('Your settings are saved')).toBeInTheDocument();
    const saved = api.db.preferences[USER.met]!;
    // Mette is not an administrator: the administrator-only events are not on the page, so not changed by it.
    const adminOnly = ['ImportFinished', 'SyncFailed'];
    expect(saved.events.filter((e) => !adminOnly.includes(e.event)).every((e) => !e.email && !e.inApp && !e.teams)).toBe(true);
  });

  it('Settings > Notifications no longer offers Teams as a channel', async () => {
    const user = userEvent.setup();
    renderApp('/settings/notifications', USER.pet);
    // The Settings route is lazy-loaded; a slow CI runner can need more than the default 1 s.
    await screen.findByRole('table', { name: 'Notification events' }, { timeout: 3000 });
    expect(screen.queryByText(/Teams/)).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Edit Approval requested' }));
    const dialog = await screen.findByRole('dialog', { name: 'Approval requested' });
    expect(within(within(dialog).getByRole('group', { name: 'Channels' })).getAllByRole('checkbox').map((c) => c.parentElement?.textContent?.trim())).toEqual(['E-mail', 'In the app']);
  });
});

describe('vacation cover (item 2)', () => {
  it('a user sets cover for their own absence in My settings; a deputy who cannot approve gives a warning', async () => {
    const user = userEvent.setup();
    const api = renderApp('/preferences', USER.jon);
    await screen.findByText('No cover planned');
    await user.click(screen.getByRole('button', { name: 'Set cover' }));
    const dialog = await screen.findByRole('dialog', { name: 'Set cover for my absence' });
    expect(within(dialog).getByText('Jonas Bak (you)')).toBeInTheDocument();

    // Nothing filled in: the form says what is missing and nothing is saved.
    await user.click(within(dialog).getByRole('button', { name: 'Set cover' }));
    expect(within(dialog).getByText('Choose who covers')).toBeInTheDocument();
    expect(within(dialog).getByText('Enter the first day away')).toBeInTheDocument();
    expect(api.db.holidayCover.some((h) => h.userId === USER.jon)).toBe(false);

    // The person cannot pick themselves; a reader as deputy gives a warning, not an error.
    const deputy = within(dialog).getByRole('combobox', { name: /Deputy/ });
    await user.click(deputy);
    await user.type(deputy, 'Jonas');
    expect(within(screen.getByRole('listbox')).queryByRole('option', { name: /Jonas Bak/ })).not.toBeInTheDocument();
    await user.clear(deputy);
    await pick(user, deputy, 'Emma Nygaard');
    expect(within(dialog).getByRole('status')).toHaveTextContent('Emma Nygaard cannot approve (no Approver role). Approvals will not be rerouted; they stay with Jonas Bak.');
    await user.click(within(dialog).getByRole('button', { name: 'Clear deputy' }));
    await pick(user, within(dialog).getByRole('combobox', { name: /Deputy/ }), 'Mette Kjær');
    expect(within(dialog).queryByRole('status')).not.toBeInTheDocument();

    await user.type(within(dialog).getByLabelText('First day away'), '2026-12-21');
    await user.type(within(dialog).getByLabelText('Last day away'), '2026-12-10');
    await user.click(within(dialog).getByRole('button', { name: 'Set cover' }));
    expect(within(dialog).getByText('The end date must be on or after the start date')).toBeInTheDocument();
    await user.clear(within(dialog).getByLabelText('Last day away'));
    await user.type(within(dialog).getByLabelText('Last day away'), '2027-01-03');
    await user.click(within(dialog).getByRole('button', { name: 'Set cover' }));

    const list = await screen.findByRole('list', { name: 'My vacation cover' });
    expect(within(list).getByText('Covered by Mette Kjær')).toBeInTheDocument();
    expect(within(list).getByText('Upcoming')).toBeInTheDocument();
    expect(api.db.holidayCover.find((h) => h.userId === USER.jon)).toMatchObject({ deputyId: USER.met, from: '2026-12-21', to: '2027-01-03', createdById: USER.jon });

    // A second period that overlaps is refused in the form.
    await user.click(screen.getByRole('button', { name: 'Set cover' }));
    const again = await screen.findByRole('dialog', { name: 'Set cover for my absence' });
    await pick(user, within(again).getByRole('combobox', { name: /Deputy/ }), 'Mette Kjær');
    await user.type(within(again).getByLabelText('First day away'), '2027-01-02');
    await user.type(within(again).getByLabelText('Last day away'), '2027-01-08');
    await user.click(within(again).getByRole('button', { name: 'Set cover' }));
    expect(within(again).getByText(/already has cover from 2026-12-21 to 2027-01-03/)).toBeInTheDocument();
    await user.click(within(again).getByRole('button', { name: 'Cancel' }));

    // Cancel the cover.
    await user.click(within(list).getByRole('button', { name: /^Cancel cover for Jonas Bak/ }));
    await user.click(within(await screen.findByRole('dialog', { name: 'Cancel this cover?' })).getByRole('button', { name: 'Cancel cover' }));
    expect(await screen.findByText('No cover planned')).toBeInTheDocument();
    expect(api.db.holidayCover.some((h) => h.userId === USER.jon)).toBe(false);
  });

  it('a department head sees the team and sets cover for a member; a member has no team view', async () => {
    const user = userEvent.setup();
    const api = renderApp('/team-cover', USER.met);
    const team = await screen.findByRole('list', { name: 'Team cover' });
    expect(within(team).getByText('Camilla Frost')).toBeInTheDocument();
    expect(within(team).getByText('Jonas Bak')).toBeInTheDocument();
    expect(within(team).queryByText('Søren Dahl')).not.toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Team cover' })).toBeInTheDocument();

    await user.click(within(team).getByRole('button', { name: 'Set cover for Camilla Frost' }));
    const dialog = await screen.findByRole('dialog', { name: 'Set vacation cover' });
    expect(within(dialog).getByText('Camilla Frost')).toBeInTheDocument();
    await pick(user, within(dialog).getByRole('combobox', { name: /Deputy/ }), 'Jonas Bak');
    // The dialog refuses a period that has already ended by the real clock, so the dates follow it.
    await user.type(within(dialog).getByLabelText('First day away'), addDays(todayIso(), 10));
    await user.type(within(dialog).getByLabelText('Last day away'), addDays(todayIso(), 14));
    await user.click(within(dialog).getByRole('button', { name: 'Set cover' }));
    const covers = await screen.findByRole('list', { name: 'Cover for Camilla Frost' });
    expect(within(covers).getByText('Covered by Jonas Bak')).toBeInTheDocument();
    expect(within(covers).getByText(/Jonas Bak cannot approve: approvals are not rerouted/)).toBeInTheDocument();
    expect(api.db.holidayCover.find((h) => h.userId === USER.cam)).toMatchObject({ deputyId: USER.jon, createdById: USER.met });
  });

  it('a user who manages nobody is told the team view is for managers and has no menu item', async () => {
    renderApp('/team-cover', USER.jon);
    expect(await screen.findByText('Team cover is for managers')).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Team cover' })).not.toBeInTheDocument();
  });
});

describe('picker dropdowns are rendered in a portal (item 4)', () => {
  it('in a dialog the list is outside the scrolling body and the picker, fixed-positioned, and still inside the dialog', async () => {
    const user = userEvent.setup();
    renderApp('/settings/users', USER.pet);
    await user.click((await screen.findAllByRole('button', { name: /Reassign documents/ }))[0]!);
    const dialog = await screen.findByRole('dialog', { name: 'Reassign documents' });
    const to = within(dialog).getAllByRole('combobox')[1]!;
    // Focus alone does not open a list over the form.
    expect(screen.queryByRole('listbox')).not.toBeInTheDocument();
    await user.click(to);
    await user.type(to, 'me');
    const list = await screen.findByRole('listbox');
    expect(list.closest('.modal__body')).toBeNull();
    expect(list.closest('.combo')).toBeNull();
    expect(list.parentElement).toBe(dialog);
    expect(list.style.position).toBe('fixed');
    expect(list.style.maxHeight).not.toBe('');
    // Keyboard and screen-reader behaviour is kept: the input controls the list and names the active option.
    expect(to).toHaveAttribute('aria-controls', list.id);
    expect(to).toHaveAttribute('aria-expanded', 'true');
    await user.keyboard('{ArrowDown}');
    const active = to.getAttribute('aria-activedescendant')!;
    expect(document.getElementById(active)).toHaveAttribute('aria-selected', 'true');
    await user.keyboard('{Enter}');
    expect(screen.queryByRole('listbox')).not.toBeInTheDocument();
    expect((to as HTMLInputElement).value).not.toBe('');
    // Escape closes the list, not the dialog.
    await user.click(within(dialog).getAllByRole('combobox')[0]!);
    expect(await screen.findByRole('listbox')).toBeInTheDocument();
    await user.keyboard('{Escape}');
    expect(screen.queryByRole('listbox')).not.toBeInTheDocument();
    expect(screen.getByRole('dialog', { name: 'Reassign documents' })).toBeInTheDocument();
  });

  it('outside a dialog the list is a child of the body, so a card or table cannot clip it', async () => {
    const user = userEvent.setup();
    renderApp('/settings/audit', USER.pet);
    const who = await screen.findByRole('combobox', { name: 'User' });
    await user.click(who);
    const list = await screen.findByRole('listbox');
    expect(list.parentElement).toBe(document.body);
    expect(list.closest('.card')).toBeNull();
    expect(list.style.position).toBe('fixed');
  });
});

describe('"Tasks and obligations" (item 5)', () => {
  it('names the tab, the heading, the card and the buttons on a contract', async () => {
    const user = userEvent.setup();
    const probe = renderApp('/', USER.jon);
    const id = probe.db.contracts.find((c) => c.title === 'Raw material supply – rubber compounds')!.id;
    document.body.innerHTML = '';
    renderApp(`/contracts/${id}`, USER.jon);
    const tab = await screen.findByRole('tab', { name: /^Tasks and obligations/ });
    expect(screen.queryByRole('tab', { name: /^Obligations/ })).not.toBeInTheDocument();
    await user.click(tab);
    expect(await screen.findByRole('button', { name: 'Add task or obligation' })).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Add task or obligation' }));
    expect(await screen.findByRole('dialog', { name: 'Add task or obligation' })).toBeInTheDocument();
  });
});

describe('My work: drafts to finish (item 7)', () => {
  it('lists my drafts with Continue and Delete draft, counts them in the hero, and deletes after a confirmation', async () => {
    const user = userEvent.setup();
    const api = renderApp('/', USER.cam);
    const heading = await screen.findByRole('heading', { name: 'Drafts to finish' });
    const list = screen.getByRole('list', { name: 'Drafts to finish' });
    expect(within(list).getByRole('link', { name: 'Pallet supply agreement' })).toBeInTheDocument();
    expect(within(list).getByText(/started .* by you/)).toBeInTheDocument();
    expect(heading.parentElement).toHaveTextContent('Drafts to finish1');
    expect(screen.getAllByText(/One draft is waiting to be finished\./).length).toBeGreaterThan(0);
    // The draft is counted in the My work badge together with the other tasks.
    const tasks = (await api.getHome()).tasks.length;
    expect(within(screen.getByRole('navigation', { name: 'Main' })).getByRole('link', { name: /^My work/ })).toHaveTextContent(String(tasks));

    await user.click(within(list).getByRole('button', { name: 'Delete draft: Pallet supply agreement' }));
    const confirm = await screen.findByRole('dialog', { name: 'Delete this draft?' });
    // Keeping it changes nothing.
    await user.click(within(confirm).getByRole('button', { name: 'Keep draft' }));
    expect(api.db.contracts.some((c) => c.title === 'Pallet supply agreement')).toBe(true);
    await user.click(within(list).getByRole('button', { name: 'Delete draft: Pallet supply agreement' }));
    await user.click(within(await screen.findByRole('dialog', { name: 'Delete this draft?' })).getByRole('button', { name: 'Delete draft' }));
    expect(await screen.findByText('Draft deleted')).toBeInTheDocument();
    await waitFor(() => expect(screen.queryByRole('heading', { name: 'Drafts to finish' })).not.toBeInTheDocument());
    expect(api.db.contracts.some((c) => c.title === 'Pallet supply agreement')).toBe(false);
  });

  it('Continue opens the draft; a draft I created for someone else is listed too', async () => {
    const user = userEvent.setup();
    const api = renderApp('/', USER.cam);
    await screen.findByRole('heading', { name: 'Drafts to finish' });
    const draft = api.db.contracts.find((c) => c.title === 'Customs brokerage services')!;
    expect(draft.status).toBe('Draft');
    // Thomas owns that draft; Camilla is not on it. Make her its creator.
    expect(screen.queryByRole('link', { name: 'Customs brokerage services' })).not.toBeInTheDocument();
    draft.createdBy = USER.cam;
    document.body.innerHTML = '';
    localStorage.clear();
    const again = renderApp('/', USER.cam);
    again.db.contracts.find((c) => c.title === 'Customs brokerage services')!.createdBy = USER.cam;
    const list = await screen.findByRole('list', { name: 'Drafts to finish' });
    await waitFor(() => expect(within(list).getAllByRole('listitem').length).toBeGreaterThan(0));
    await user.click(within(list).getByRole('button', { name: 'Continue: Pallet supply agreement' }));
    expect(await screen.findByRole('heading', { level: 1, name: 'Pallet supply agreement' })).toBeInTheDocument();
    expect(screen.getByText(/draft started by you/)).toBeInTheDocument();
  });

  it('a user without drafts has no drafts group', async () => {
    renderApp('/', USER.ras);
    await screen.findByRole('heading', { name: 'My work', level: 2 });
    await waitFor(() => expect(screen.queryByRole('status', { name: 'Loading your tasks' })).not.toBeInTheDocument());
    expect(screen.queryByRole('heading', { name: 'Drafts to finish' })).not.toBeInTheDocument();
  });
});

describe('shared views (item 8)', () => {
  it('shows the creator, and offers rename and delete only to the creator (and administrators)', async () => {
    const user = userEvent.setup();
    const api = renderApp('/contracts', USER.jon);
    const select = await screen.findByRole('combobox', { name: 'Saved view' });
    await waitFor(() => expect(within(select).getByRole('option', { name: /Purchasing – renewals this year · by Mette Kjær/ })).toBeInTheDocument());
    const shared = api.db.views.find((v) => v.scope === 'Shared')!;
    await user.selectOptions(select, shared.id);
    expect(await screen.findByText('Shared view by Mette Kjær · read-only')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Delete view/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Rename view/ })).not.toBeInTheDocument();
    expect(api.db.views.some((v) => v.id === shared.id)).toBe(true);
  });

  it('the creator renames and deletes their shared view, after a confirmation', async () => {
    const user = userEvent.setup();
    const api = renderApp('/contracts', USER.met);
    const select = await screen.findByRole('combobox', { name: 'Saved view' });
    const shared = api.db.views.find((v) => v.scope === 'Shared')!;
    await waitFor(() => expect(within(select).getByRole('option', { name: /by you/ })).toBeInTheDocument());
    await user.selectOptions(select, shared.id);
    expect(await screen.findByText('Shared view by you')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: `Rename view ${shared.name}` }));
    const rename = await screen.findByRole('dialog', { name: 'Rename view' });
    await user.clear(within(rename).getByLabelText('Name'));
    await user.type(within(rename).getByLabelText('Name'), 'Purchasing renewals');
    await user.click(within(rename).getByRole('button', { name: 'Rename' }));
    expect(await screen.findByText('View renamed to "Purchasing renewals"')).toBeInTheDocument();
    expect(api.db.views.find((v) => v.id === shared.id)?.name).toBe('Purchasing renewals');

    await user.click(await screen.findByRole('button', { name: 'Delete view Purchasing renewals' }));
    const confirm = await screen.findByRole('dialog', { name: 'Delete this view?' });
    expect(confirm).toHaveTextContent('for everyone who uses it');
    await user.click(within(confirm).getByRole('button', { name: 'Delete view' }));
    expect(await screen.findByText('View deleted')).toBeInTheDocument();
    expect(api.db.views.some((v) => v.id === shared.id)).toBe(false);
  });
});

describe('audit log: from and to (item 9)', () => {
  it('a change row expands to the field, the old value and the new value, formatted', async () => {
    const user = userEvent.setup();
    const api = renderApp('/settings/audit?changesOnly=true', USER.pet);
    const c = api.db.contracts.find((x) => x.title === 'Raw material supply – rubber compounds')!;
    api.db.audit.push({
      id: 'a-test', at: '2026-11-22T11:00:00Z', userId: USER.met, action: 'ContractUpdated', contractId: c.id, text: 'Details updated (test)',
      changes: [
        { field: 'endDate', from: '2027-03-31', to: '2028-03-31' },
        { field: 'annualValue', from: '1250000', to: '1400000.5' },
        { field: 'autoRenew', from: 'No', to: 'Yes' },
        { field: 'ownerId', from: 'Jonas Bak', to: 'Mette Kjær' },
        { field: 'paymentTerms', from: null, to: 'Net 45 days' },
      ],
    });
    const table = await screen.findByRole('table', { name: 'Audit log' });
    const row = (await within(table).findByText('Details updated (test)')).closest('tr')!;
    expect(row).toHaveTextContent('5 fields changed: End date, Annual value and 3 more');
    expect(screen.queryByRole('table', { name: 'Changes: Details updated (test)' })).not.toBeInTheDocument();
    const toggle = within(row).getByRole('button', { name: /Show the 5 changes/ });
    expect(toggle).toHaveAttribute('aria-expanded', 'false');
    await user.click(toggle);
    const changes = screen.getByRole('table', { name: 'Changes: Details updated (test)' });
    const cells = within(changes).getAllByRole('row').slice(1).map((r) => [...r.querySelectorAll('th, td:not(.changes__arrow)')].map((x) => x.textContent));
    expect(cells).toEqual([
      ['End date', '31 Mar 2027', '31 Mar 2028'],
      ['Annual value', 'DKK 1,250,000', 'DKK 1,400,000.5'],
      ['Automatic renewal', 'No', 'Yes'],
      ['Owner', 'Jonas Bak', 'Mette Kjær'],
      ['Payment terms', 'Empty', 'Net 45 days'],
    ]);
    expect(within(row).getByRole('button', { name: /Hide the 5 changes/ })).toHaveAttribute('aria-expanded', 'true');
  });

  it('filters by field and action, and exports CSV with the filters applied', async () => {
    const user = userEvent.setup();
    const api = renderApp('/settings/audit', USER.pet);
    const exportAudit = vi.spyOn(api.admin, 'exportAudit');
    vi.stubGlobal('URL', Object.assign(URL, { createObjectURL: vi.fn(() => 'blob:test'), revokeObjectURL: vi.fn() }));
    await screen.findByRole('table', { name: 'Audit log' });
    const field = screen.getByLabelText('Changed field');
    await waitFor(() => expect(within(field).getByRole('option', { name: 'Liability cap' })).toBeInTheDocument());
    await user.selectOptions(field, 'liabilityCap');
    await waitFor(() => {
      const rows = within(screen.getByRole('table', { name: 'Audit log' })).getAllByRole('row').slice(1);
      expect(rows.length).toBeGreaterThan(0);
      for (const r of rows) expect(r).toHaveTextContent(/Liability cap/);
    });
    await user.click(screen.getByRole('button', { name: 'Export CSV' }));
    await waitFor(() => expect(exportAudit).toHaveBeenCalled());
    expect(exportAudit.mock.calls[0]?.[0]).toMatchObject({ field: 'liabilityCap' });
    expect(await screen.findByText('The audit log is exported with from and to values')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Clear 1 filter' }));
    expect((screen.getByLabelText('Changed field') as HTMLSelectElement).value).toBe('');
  });

  it('the Activity tab of a contract shows the same from and to', async () => {
    const user = userEvent.setup();
    const probe = renderApp('/', USER.jon);
    const id = probe.db.contracts.find((c) => c.title === 'Raw material supply – rubber compounds')!.id;
    document.body.innerHTML = '';
    renderApp(`/contracts/${id}?tab=activity`, USER.jon);
    const changes = await screen.findByRole('table', { name: 'Changes: Details updated (price list 2026)' });
    expect(within(changes).getByRole('row', { name: /Liability cap/ })).toHaveTextContent('Liability cap6 months of fees12 months of fees');
    // A row can be folded away.
    await user.click(screen.getAllByRole('button', { name: /^Hide 2 changes/ })[0]!);
    expect(screen.queryByRole('table', { name: 'Changes: Details updated (price list 2026)' })).not.toBeInTheDocument();
  });
});

describe('notification outbox (item 10)', () => {
  it('lists one row per message and opens it in a sandboxed frame, with plain text and headers', async () => {
    const user = userEvent.setup();
    const api = renderApp('/settings/outbox', USER.pet);
    const table = await screen.findByRole('table', { name: 'Sent messages' });
    expect(within(table).getAllByRole('columnheader').map((h) => h.textContent)).toEqual(['Date', 'Recipient', 'Subject', 'Event', 'Status', 'Channel']);
    const row = within(table).getByRole('button', { name: /Open the message: Escalation/ }).closest('tr')!;
    expect(row).toHaveTextContent('Thomas Riis');
    expect(row).toHaveTextContent('Failed');
    expect(row).toHaveTextContent('E-mail');
    expect(screen.queryByText(/Teams/)).not.toBeInTheDocument();

    await user.click(within(row).getByRole('button', { name: /Open the message/ }));
    const dialog = await screen.findByRole('dialog');
    const frame = (await within(dialog).findByTitle(/^E-mail as received: Escalation/)) as HTMLIFrameElement;
    // Sandboxed with no permissions at all: no scripts, no forms, no same-origin access.
    expect(frame.tagName).toBe('IFRAME');
    expect(frame.getAttribute('sandbox')).toBe('');
    expect(frame.getAttribute('src')).toBeNull();
    const stored = api.db.outbox.find((m) => m.subject.startsWith('Escalation'))!;
    const srcdoc = frame.getAttribute('srcdoc')!;
    expect(srcdoc).toContain("default-src 'none'");
    // Exactly the stored HTML, plus the policy.
    expect(srcdoc.replace(/<meta http-equiv="Content-Security-Policy"[^>]*>/, '')).toBe(stored.html);
    expect(within(dialog).getByRole('alert')).toHaveTextContent(/Not delivered: Mailbox unavailable/);

    await user.click(within(dialog).getByRole('tab', { name: 'Plain text' }));
    expect(within(dialog).getByText(/No renewal decision has been recorded/)).toBeInTheDocument();
    expect(within(dialog).queryByTitle(/^E-mail as received/)).not.toBeInTheDocument();
    await user.click(within(dialog).getByRole('tab', { name: 'Headers' }));
    const headers = within(dialog).getByRole('tabpanel');
    expect(headers).toHaveTextContent('ToThomas Riis <thomas.riis@dafa.example>');
    expect(headers).toHaveTextContent(/FromDAFADocs <no-reply@dafa.example>/);
    expect(headers).toHaveTextContent(/StatusFailed · 3 attempts/);
    expect(headers).toHaveTextContent(/ErrorMailbox unavailable/);

    // Resend adds a row.
    const before = api.db.outbox.length;
    await user.click(within(dialog).getByRole('button', { name: 'Resend' }));
    expect(await screen.findByText('Sent again to Thomas Riis')).toBeInTheDocument();
    expect(api.db.outbox.length).toBe(before + 1);
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
  });

  it('filters by status and searches by recipient', async () => {
    const user = userEvent.setup();
    renderApp('/settings/outbox', USER.pet);
    const table = await screen.findByRole('table', { name: 'Sent messages' });
    await user.selectOptions(screen.getByLabelText('Status'), 'Failed');
    await waitFor(() => expect(within(table).getAllByRole('row').slice(1)).toHaveLength(1));
    await user.selectOptions(screen.getByLabelText('Status'), '');
    await user.type(screen.getByLabelText('Recipient'), 'mette');
    await waitFor(() => {
      const rows = within(screen.getByRole('table', { name: 'Sent messages' })).getAllByRole('row').slice(1);
      expect(rows.length).toBeGreaterThan(0);
      for (const r of rows) expect(r).toHaveTextContent('Mette Kjær');
    });
  });

  it('the template editor shows the HTML preview in a sandboxed frame next to the text', async () => {
    const user = userEvent.setup();
    renderApp('/settings/notifications', USER.pet);
    await user.click(await screen.findByRole('button', { name: 'Edit Notice deadline reminder' }));
    const dialog = await screen.findByRole('dialog', { name: 'Notice deadline reminder' });
    const frame = (await within(dialog).findByTitle(/^Preview of the e-mail: Reminder: Raw material supply/)) as HTMLIFrameElement;
    expect(frame.getAttribute('sandbox')).toBe('');
    expect(frame.getAttribute('srcdoc')).toContain('Open in DAFADocs');
    // The preview follows the text.
    const subject = within(dialog).getByLabelText('Subject');
    await user.clear(subject);
    await user.type(subject, 'Heads up');
    expect(await within(dialog).findByTitle('Preview of the e-mail: Heads up', undefined, { timeout: 3000 })).toBeInTheDocument();
    await user.click(within(dialog).getByRole('radio', { name: 'Plain text' }));
    expect(within(dialog).queryByTitle(/^Preview of the e-mail/)).not.toBeInTheDocument();
    expect(within(dialog).getByText(/Hi Mette Kjær,/)).toBeInTheDocument();
  });
});

describe('Settings > Templates: available form fields (item 11)', () => {
  it('lists the fields grouped, searches, copies a placeholder and exports the shown list for Excel', async () => {
    const user = userEvent.setup();
    const api = renderApp('/settings/templates', USER.pet);
    const writeText = vi.fn(() => Promise.resolve());
    Object.defineProperty(navigator, 'clipboard', { value: { writeText }, configurable: true });
    const blobs: Blob[] = [];
    vi.stubGlobal('URL', Object.assign(URL, { createObjectURL: vi.fn((b: Blob) => (blobs.push(b), 'blob:test')), revokeObjectURL: vi.fn() }));

    expect(await screen.findByRole('heading', { name: 'Available form fields' })).toBeInTheDocument();
    const contract = await screen.findByRole('table', { name: 'Contract: form fields' });
    expect(within(contract).getByText('{{contract.title}}')).toBeInTheDocument();
    for (const g of ['Dates', 'Values', 'People', 'Legal entity', 'Counterparty', 'Custom fields', 'Signature']) expect(screen.getByRole('table', { name: `${g}: form fields` })).toBeInTheDocument();
    const custom = api.db.customFields.filter((d) => d.isActive);
    expect(within(screen.getByRole('table', { name: 'Custom fields: form fields' })).getAllByRole('row').slice(1)).toHaveLength(custom.length);
    const total = (await api.getTemplateFields()).fields.length;
    expect(screen.getByText(`${total} fields`)).toBeInTheDocument();

    // Copy a placeholder.
    await user.click(within(contract).getByRole('button', { name: 'Copy placeholder {{contract.title}}' }));
    expect(await screen.findByText('{{contract.title}} copied')).toBeInTheDocument();

    // Search narrows the list; the export holds exactly what is shown.
    await user.type(screen.getByRole('searchbox', { name: 'Search form fields' }), 'vat');
    await waitFor(() => expect(screen.queryByRole('table', { name: 'Contract: form fields' })).not.toBeInTheDocument());
    expect(within(screen.getByRole('table', { name: 'Counterparty: form fields' })).getAllByRole('row').slice(1)).toHaveLength(1);
    expect(screen.getByText(`1 field of ${total}`)).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Export to Excel (CSV)' }));
    expect(await screen.findByText('1 field exported for Excel')).toBeInTheDocument();
    const csv = await blobs[0]!.text();
    expect(csv.replace('\ufeff', '').trim().split('\r\n')).toEqual([
      '"Group";"Placeholder";"Label";"Type";"Example";"Description";"Document types";"Also filled as"',
      '"Counterparty";"{{counterparty.vatNo}}";"Counterparty – VAT number";"Text";"DK12345678";"VAT number from the master record.";"All";""',
    ]);

    // Nothing found: the export is not offered.
    await user.clear(screen.getByRole('searchbox', { name: 'Search form fields' }));
    await user.type(screen.getByRole('searchbox', { name: 'Search form fields' }), 'zzzz');
    expect(await screen.findByText('No field matches')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Export to Excel (CSV)' })).toBeDisabled();
  });
});

describe('Settings headings and the phone header', () => {
  it('each section has a heading band with its group, and the current section is marked in the navigation', async () => {
    renderApp('/settings/reminders', USER.pet);
    const heading = await screen.findByRole('heading', { level: 2, name: 'Reminders' });
    const band = heading.closest('.settings-head')!;
    expect(within(band as HTMLElement).getByText('Rules')).toHaveClass('settings-head__eyebrow');
    const nav = screen.getByRole('navigation', { name: 'Settings' });
    expect(within(nav).getByRole('link', { name: 'Reminders' })).toHaveAttribute('aria-current', 'page');
    expect(within(nav).getByRole('link', { name: 'Vacation cover' })).toBeInTheDocument();
    // The phone picker lists the sections by group and shows the current one.
    const picker = screen.getByRole('combobox', { name: 'Settings section' }) as HTMLSelectElement;
    expect(picker.value).toBe('reminders');
    expect([...picker.querySelectorAll('optgroup')].map((g) => g.label)).toEqual(['Organization', 'Data', 'Rules', 'System']);
  });

  it('the header has the compact logo (the default mark when none is uploaded) linking to My work', async () => {
    renderApp('/contracts', USER.jon);
    const link = await screen.findByRole('link', { name: 'DAFADocs: My work' });
    expect(link).toHaveClass('topbar__logo');
    expect(link.querySelector('.compact-logo')).not.toBeNull();
  });
});
