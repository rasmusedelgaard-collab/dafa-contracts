// December 2026: Settings > Document types: move every document of a type to another type, then delete the type.
import { describe, expect, it } from 'vitest';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { createMockApi } from '../../api/mock/mockApi';
import { USER } from '../../api/mock/seed';
import { renderWith, TODAY } from '../../test/renderApp';

function setup(inApproval = false) {
  const api = createMockApi({ today: TODAY, userId: USER.pet });
  const old = { id: 'old-lease', name: 'Lease and property', isActive: false, side: 'Buy' as const };
  api.db.contractTypes.push(old);
  const docs = api.db.contracts.filter((c) => c.status === 'Active').slice(0, 2);
  for (const c of docs) c.typeId = old.id;
  if (inApproval) api.db.contracts.find((c) => c.status === 'InApproval')!.typeId = old.id;
  api.db.approvalRules.push({ ...api.db.approvalRules[0]!, id: 'lease-rule', name: 'Leases', typeId: old.id });
  api.db.customFields.push({ ...api.db.customFields[0]!, id: 'deposit', key: 'deposit', label: 'Deposit', contractTypeIds: [old.id] });
  api.db.r4!.templateMeta[api.db.templates[0]!.id]!.typeIds = [old.id];
  renderWith(api, '/settings/contract-types');
  return { api, old, docs };
}
const open = async (user: ReturnType<typeof userEvent.setup>) => {
  await user.click(await screen.findByRole('button', { name: 'Move documents from Lease and property' }));
  const dialog = await screen.findByRole('dialog', { name: 'Move documents from Lease and property' });
  await within(dialog).findByLabelText('Move to');
  return dialog;
};

describe('move documents to another type', () => {
  it('moves the documents, says how the figures change, and deletes the old type', async () => {
    const user = userEvent.setup();
    const { api, old, docs } = setup();
    const dialog = await open(user);
    expect(within(dialog).getByText('2 documents')).toBeInTheDocument();
    expect(within(dialog).getByText(/Deposit/)).toBeInTheDocument();
    const loan = api.db.contractTypes.find((t) => t.name === 'Loan, bank & guarantee')!;
    const property = api.db.contractTypes.find((t) => t.name === 'Property lease')!;
    await user.selectOptions(within(dialog).getByLabelText('Move to'), loan.id);
    expect(within(dialog).getByText(/count as spend today and will count as neither spend nor revenue/)).toBeInTheDocument();
    await user.selectOptions(within(dialog).getByLabelText('Move to'), property.id);
    expect(within(dialog).queryByText(/count as spend today/)).not.toBeInTheDocument();
    // Offered ticked for an inactive type, and it names what goes with the type.
    expect(within(dialog).getByRole('checkbox', { name: /Delete Lease and property afterwards, with its approval rule “Leases”/ })).toBeChecked();
    await user.click(within(dialog).getByRole('button', { name: 'Move and delete type' }));
    await waitFor(() => expect(api.db.contractTypes.some((t) => t.id === old.id)).toBe(false));
    for (const c of docs) expect(api.db.contracts.find((x) => x.id === c.id)?.typeId).toBe(property.id);
    expect(api.db.customFields.find((d) => d.key === 'deposit')?.contractTypeIds).toEqual([property.id]);
    expect(api.db.r4!.templateMeta[api.db.templates[0]!.id]!.typeIds).toEqual([property.id]);
    expect(api.db.approvalRules.some((r) => r.id === 'lease-rule')).toBe(false);
    await waitFor(() => expect(within(screen.getByRole('list', { name: 'Document types' })).queryByText(/Lease and property/)).not.toBeInTheDocument());
  });

  it('asks for a target, and does not offer the type itself or an inactive one', async () => {
    const user = userEvent.setup();
    const { api, docs } = setup();
    api.db.contractTypes.push({ id: 'x', name: 'Retired type', isActive: false, side: 'Buy' });
    const dialog = await open(user);
    const names = within(within(dialog).getByLabelText('Move to')).getAllByRole('option').map((o) => o.textContent);
    expect(names).toContain('Supplier: Property lease');
    expect(names.join()).not.toMatch(/Lease and property|Retired type/);
    await user.click(within(dialog).getByRole('button', { name: 'Move and delete type' }));
    expect(await within(dialog).findByText('Choose the type to move the documents to.')).toBeInTheDocument();
    expect(docs.every((c) => api.db.contracts.find((x) => x.id === c.id)?.typeId === 'old-lease')).toBe(true);
  });

  it('leaves documents in approval and keeps the type', async () => {
    const user = userEvent.setup();
    const { api, old } = setup(true);
    const dialog = await open(user);
    expect(within(dialog).getByText(/1 document in approval cannot change now/)).toBeInTheDocument();
    expect(within(dialog).queryByRole('checkbox')).not.toBeInTheDocument();
    await user.selectOptions(within(dialog).getByLabelText('Move to'), api.db.contractTypes.find((t) => t.name === 'Property lease')!.id);
    await user.click(within(dialog).getByRole('button', { name: 'Move 2 documents' }));
    await waitFor(() => expect(api.db.contracts.filter((c) => c.typeId === old.id)).toHaveLength(1));
    expect(api.db.contractTypes.some((t) => t.id === old.id)).toBe(true);
  });
});
