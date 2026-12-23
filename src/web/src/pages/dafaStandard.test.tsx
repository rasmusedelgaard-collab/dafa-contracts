import { describe, expect, it } from 'vitest';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { USER } from '../api/mock/seed';
import { createMockApi } from '../api/mock/mockApi';
import { renderApp, renderWith, TODAY } from '../test/renderApp';

/** Opens a draft purchase contract with these payment terms, signed in as `userId`. */
function openDraft(paymentTerms: string, userId: string) {
  const api = createMockApi({ today: TODAY, userId });
  const c = api.db.contracts.find((x) => x.title === 'Pallet supply agreement')!;
  c.paymentTerms = paymentTerms;
  renderWith(api, `/contracts/${c.id}`);
  return c;
}

describe('Settings > DAFA standard', () => {
  it('lists the starting rules and changes a limit', async () => {
    const user = userEvent.setup();
    const api = renderApp('/settings/dafa-standard', USER.pet);
    expect(await screen.findByText('At least 60 days')).toBeInTheDocument();
    expect(screen.getByText('At most 30 days')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Edit Payment terms, Supplier documents' }));
    const dialog = await screen.findByRole('dialog');
    const limit = within(dialog).getByLabelText('At least (days)');
    await user.clear(limit);
    await user.click(within(dialog).getByRole('button', { name: 'Save' }));
    expect(await within(dialog).findByText('Enter a number')).toBeInTheDocument();
    await user.type(limit, '45');
    await user.click(within(dialog).getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('At least 45 days')).toBeInTheDocument();
    expect(api.db.standardRules!.find((r) => r.side === 'Buy' && r.field === 'paymentTerms')!.minValue).toBe(45);
  });

  it('adds a rule for a text field with words', async () => {
    const user = userEvent.setup();
    const api = renderApp('/settings/dafa-standard', USER.pet);
    await user.click(await screen.findByRole('button', { name: 'Add rule' }));
    const dialog = await screen.findByRole('dialog');
    await user.selectOptions(within(dialog).getByLabelText('Field'), 'governingLaw');
    await user.type(within(dialog).getByLabelText('Words'), 'Swedish, svensk');
    await user.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(api.db.standardRules!.at(-1)).toMatchObject({ field: 'governingLaw', operator: 'Contains', values: ['Swedish', 'svensk'], side: 'Buy' });
  });
});

describe('DAFA standard on a document', () => {
  it('flags the payment terms while they are chosen in Edit details', async () => {
    const user = userEvent.setup();
    openDraft('Net 60 days', USER.pet);
    await user.click((await screen.findAllByRole('button', { name: /Edit details/ }))[0]!);
    const dialog = await screen.findByRole('dialog');
    await user.selectOptions(within(dialog).getByLabelText(/^Payment terms/), 'Net 30 days');
    expect(await within(dialog).findByText('Payment terms: Net 30 days')).toBeInTheDocument();
    expect(within(dialog).getByText('Outside standard')).toBeInTheDocument();
    await user.selectOptions(within(dialog).getByLabelText(/^Payment terms/), 'Net 60 days');
    await waitFor(() => expect(within(dialog).queryByText('Outside standard')).not.toBeInTheDocument());
  });

  it('asks for the reason before a draft is submitted, and shows it on the approval tab', async () => {
    const user = userEvent.setup();
    const c = openDraft('Net 30 days', USER.cam);
    await user.click((await screen.findAllByRole('button', { name: /Submit for approval/ }))[0]!);
    const dialog = await screen.findByRole('dialog');
    await user.click(within(dialog).getByRole('button', { name: 'Submit for approval' }));
    expect(await within(dialog).findByText('Give a reason for the approver')).toBeInTheDocument();
    expect(c.status).toBe('Draft');
    await user.type(within(dialog).getByLabelText('Reason: payment terms'), 'Sole supplier');
    await user.click(within(dialog).getByRole('button', { name: 'Submit for approval' }));
    expect(await screen.findByText('Reason: Sole supplier')).toBeInTheDocument();
    expect(c.status).toBe('InApproval');
  });
});
