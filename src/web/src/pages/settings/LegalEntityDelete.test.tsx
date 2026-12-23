// December 2026: Settings > Legal entities: an entity without documents can be deleted.
import { describe, expect, it } from 'vitest';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { approverRoleState, BUILT_IN_ROLE_ID } from '../../api/mock/approverRoles';
import { createMockApi } from '../../api/mock/mockApi';
import { ENT, USER, entityId } from '../../api/mock/seed';
import { renderWith, TODAY } from '../../test/renderApp';

const TYPO = 'typo-entity';
function setup() {
  const api = createMockApi({ today: TODAY, userId: USER.pet });
  api.db.entities.push({ id: TYPO, name: 'Typo ApS', country: 'DK', currency: 'DKK', isActive: true });
  return api;
}

describe('delete a legal entity', () => {
  it('deletes an entity without documents after a confirmation', async () => {
    const user = userEvent.setup();
    const api = setup();
    renderWith(api, '/settings/entities');
    await user.click(await screen.findByRole('button', { name: 'Delete Typo ApS' }));
    const dialog = await screen.findByRole('dialog', { name: 'Delete Typo ApS?' });
    expect(api.db.entities.some((e) => e.id === TYPO)).toBe(true);
    await user.click(within(dialog).getByRole('button', { name: 'Delete' }));
    await waitFor(() => expect(screen.queryByRole('button', { name: 'Delete Typo ApS' })).not.toBeInTheDocument());
    expect(api.db.entities.some((e) => e.id === TYPO)).toBe(false);
  });

  it('shows the button as unavailable, with the reason, when the entity has documents', async () => {
    const api = setup();
    const used = api.db.entities.find((e) => e.id === entityId(ENT.dafa))!;
    renderWith(api, '/settings/entities');
    const button = await screen.findByRole('button', { name: `Delete ${used.name}` });
    expect(button).toBeDisabled();
    expect(button).toHaveAttribute('title', expect.stringMatching(/^Has \d+ documents\. Deactivate it instead\.$/));
  });

  it('the demo API refuses an entity in use, and removes what points at a deleted one', async () => {
    const api = setup();
    await expect(api.admin.deleteEntity(entityId(ENT.dafa))).rejects.toMatchObject({ status: 409 });
    const rule = api.db.approvalRules[0]!;
    api.db.approvalRules.push({ ...rule, id: 'typo-rule', entityId: TYPO });
    const rules = api.db.approvalRules.length;
    approverRoleState(api.db).holders.push({ id: 'typo-holder', roleId: BUILT_IN_ROLE_ID.EntityManager, scopeId: TYPO, userId: USER.kar, source: 'Manual' });
    const person = api.db.users.find((u) => u.id === USER.kar)!;
    person.managedEntityIds = [...person.managedEntityIds, TYPO];
    api.db.r4!.users[USER.kar] = { entityId: TYPO, canSendForSignature: true, signatureEntityIds: [TYPO] };
    api.db.r4!.esign.authorisedSignatories.push({ entityId: TYPO, userIds: [USER.kar], externalNames: [] });

    await api.admin.deleteEntity(TYPO);

    expect(api.db.approvalRules).toHaveLength(rules - 1);
    expect(approverRoleState(api.db).holders.some((h) => h.scopeId === TYPO)).toBe(false);
    expect(person.managedEntityIds).not.toContain(TYPO);
    // An empty limit means every entity, so the right itself goes.
    expect(api.db.r4!.users[USER.kar]).toMatchObject({ entityId: null, canSendForSignature: false, signatureEntityIds: [] });
    expect(api.db.r4!.esign.authorisedSignatories.some((a) => a.entityId === TYPO)).toBe(false);
  });
});
