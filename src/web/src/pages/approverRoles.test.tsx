// December 2026: Settings > Approver roles, the rule editor's role list, and escalation in the mock.
import { describe, expect, it } from "vitest";
import { screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { ApiError } from "../api/api";
import type { ContractInput } from "../api/types";
import { BUILT_IN_ROLE_ID } from "../api/mock/approverRoles";
import { createMockApi } from "../api/mock/mockApi";
import {
  DEP,
  ENT,
  TYP,
  USER,
  departmentId,
  entityId,
  typeId,
} from "../api/mock/seed";
import { pick } from "../test/pickers";
import { renderApp } from "../test/renderApp";
import {
  draftToRuleInput,
  roleOptions,
  ruleToDraft,
} from "../lib/settingsForms";

const TODAY = "2026-11-22";

function contract(overrides: Partial<ContractInput> = {}): ContractInput {
  return {
    title: "Approver role test",
    typeId: typeId(TYP.nda),
    supplierId: "00000005-0000-4000-8000-000000000001",
    counterpartyName: "Test Supplier ApS",
    entityId: entityId(ENT.dafa),
    departmentId: departmentId(DEP.purchasing),
    ownerId: USER.jon,
    delegateId: null,
    responsibleId: null,
    reminderRecipient: "Owner",
    startDate: "2027-01-01",
    endDate: "2028-12-31",
    noticePeriodDays: 90,
    autoRenew: false,
    renewalMonths: null,
    annualValue: 100_000,
    totalValue: null,
    currency: "DKK",
    paymentTerms: null,
    priceAdjustment: null,
    priceAdjustmentDate: null,
    governingLaw: null,
    liabilityCap: null,
    exclusivity: null,
    changeOfControl: false,
    summary: null,
    ...overrides,
  };
}

describe("approver roles in the mock API", () => {
  async function withRule(fallbackToCfo: boolean) {
    const api = createMockApi({ today: TODAY, userId: USER.pet });
    const role = await api.admin.createApproverRole({
      name: "Head of Procurement",
      scope: "Group",
      fallbackRoleId: fallbackToCfo ? BUILT_IN_ROLE_ID.GroupCFO : null,
    });
    // Two criteria (type and department) beat the seeded NDA rule.
    await api.admin.createApprovalRule({
      name: "Procurement NDAs",
      entityId: null,
      typeId: typeId(TYP.nda),
      departmentId: departmentId(DEP.purchasing),
      minValue: null,
      maxValue: null,
      priority: 0,
      stages: [
        {
          order: 1,
          approvers: [{ userId: null, role: "Role", roleId: role.id }],
        },
      ],
    });
    return { api, role };
  }

  it("escalates a role nobody holds to its fallback, and names the holder once one is set", async () => {
    const { api, role } = await withRule(true);
    await api.devLogin(USER.jon);
    const first = await api.submitContract(
      (await api.createContract(contract())).id,
    );
    expect(first.approval?.stages[0]?.steps[0]).toMatchObject({
      approverName: "Rasmus Holm",
      roleLabel: "Head of Procurement (not assigned, escalated to Group CFO)",
    });

    await api.devLogin(USER.pet);
    const listed = (await api.admin.getApproverRoles()).find(
      (r) => r.id === role.id,
    )!;
    expect(listed.gaps).toEqual([
      {
        scopeId: null,
        scopeName: null,
        escalatesTo: "Group CFO (Rasmus Holm)",
      },
    ]);
    const held = await api.admin.addApproverRoleHolder(role.id, {
      userId: USER.lou,
      scopeId: null,
    });
    expect(held.gaps).toEqual([]);
    expect(held.ruleCount).toBe(1);

    await api.devLogin(USER.jon);
    const second = await api.submitContract(
      (await api.createContract(contract({ title: "Second" }))).id,
    );
    expect(second.approval?.stages[0]?.steps[0]).toMatchObject({
      approverName: "Louise Winther",
      roleLabel: "Head of Procurement",
    });
  });

  it("stops the submission when nobody holds the role and there is no fallback", async () => {
    const { api } = await withRule(false);
    await api.devLogin(USER.jon);
    const draft = await api.createContract(contract());
    const error = await api.submitContract(draft.id).catch((e: unknown) => e);
    expect(error).toBeInstanceOf(ApiError);
    expect((error as ApiError).status).toBe(409);
    expect((error as ApiError).message).toContain("Settings > Approver roles");
  });

  it("only accepts holders who can approve, and refuses fallback loops and deleting a built-in role", async () => {
    const api = createMockApi({ today: TODAY, userId: USER.pet });
    const status = (p: Promise<unknown>) =>
      p.then(
        () => 200,
        (e: unknown) => (e as ApiError).status,
      );
    expect(
      await status(
        api.admin.addApproverRoleHolder(BUILT_IN_ROLE_ID.Legal, {
          userId: USER.jon,
          scopeId: null,
        }),
      ),
    ).toBe(400);
    expect(
      await status(
        api.admin.updateApproverRole(BUILT_IN_ROLE_ID.GroupCEO, {
          name: "Group CEO",
          scope: "Group",
          fallbackRoleId: BUILT_IN_ROLE_ID.DepartmentHead,
        }),
      ),
    ).toBe(400);
    expect(
      await status(api.admin.deleteApproverRole(BUILT_IN_ROLE_ID.Legal)),
    ).toBe(409);
  });
});

describe("rule editor role values", () => {
  it("keeps built-in kinds and sends added roles by id", () => {
    const draft = ruleToDraft({
      id: "r",
      name: "Mixed",
      entityId: null,
      typeId: null,
      departmentId: null,
      minValue: null,
      maxValue: null,
      priority: 0,
      stages: [
        {
          order: 1,
          approvers: [
            {
              userId: null,
              role: "GroupCFO",
              roleId: BUILT_IN_ROLE_ID.GroupCFO,
            },
            { userId: null, role: "Role", roleId: "custom-1" },
          ],
        },
      ],
    });
    expect(draft.stages[0]?.approvers.map((a) => a.role)).toEqual([
      "GroupCFO",
      "custom-1",
    ]);
    expect(draftToRuleInput(draft).stages[0]?.approvers).toEqual([
      { userId: null, role: "GroupCFO" },
      { userId: null, role: "Role", roleId: "custom-1" },
    ]);
  });

  it("offers active roles by name, and an inactive one only where it is already used", () => {
    const base = {
      scope: "Group" as const,
      fallbackRoleId: null,
      fallbackRoleName: null,
      order: 1,
      ruleCount: 0,
      holders: [],
      groups: [],
      gaps: [],
    };
    const roles = [
      {
        ...base,
        id: BUILT_IN_ROLE_ID.GroupCFO,
        name: "CFO",
        builtIn: "GroupCFO" as const,
        isActive: true,
      },
      { ...base, id: "old", name: "Old role", builtIn: null, isActive: false },
    ];
    expect(roleOptions(roles)).toEqual([{ value: "GroupCFO", label: "CFO" }]);
    expect(roleOptions(roles, ["old"])).toEqual([
      { value: "GroupCFO", label: "CFO" },
      { value: "old", label: "Old role (inactive)" },
    ]);
  });
});

describe("Settings > Approver roles", () => {
  it("lists the built-in roles, adds a department head and maps an Entra group", async () => {
    const user = userEvent.setup();
    const api = renderApp("/settings/approver-roles", USER.pet);
    const head = await screen.findByRole("region", {
      name: "Approver role Department head",
    });
    expect(within(head).getByText("Per department")).toBeInTheDocument();
    expect(
      within(head).getByText(/when nobody holds it, escalates to Group CFO/),
    ).toBeInTheDocument();

    const table = within(head).getByRole("table", {
      name: "Holders of Department head",
    });
    const finance = within(table).getByRole("row", { name: /^Finance/ });
    await user.click(
      within(finance).getByRole("button", {
        name: "Add a person to Department head for Finance",
      }),
    );
    const dialog = await screen.findByRole("dialog", {
      name: 'Add a holder to "Department head"',
    });
    await pick(user, within(dialog).getByLabelText("Person"), "Louise Winther");
    await user.click(within(dialog).getByRole("button", { name: "Add" }));
    expect(
      await screen.findByText('Added a holder to "Department head"'),
    ).toBeInTheDocument();
    expect(api.db.approverRoleHolders).toEqual([
      expect.objectContaining({
        roleId: BUILT_IN_ROLE_ID.DepartmentHead,
        scopeId: departmentId(DEP.finance),
        userId: USER.lou,
        source: "Manual",
      }),
    ]);

    const legal = screen.getByRole("region", { name: "Approver role Legal" });
    await user.click(
      within(legal).getByRole("button", {
        name: "Map an Entra group to Legal",
      }),
    );
    const groupDialog = await screen.findByRole("dialog", {
      name: 'Map an Entra group to "Legal"',
    });
    await user.type(
      within(groupDialog).getByLabelText("Entra group object id"),
      "not-a-guid",
    );
    await user.click(
      within(groupDialog).getByRole("button", { name: "Map group" }),
    );
    expect(
      within(groupDialog).getByText("The Entra group object id (a GUID)"),
    ).toBeInTheDocument();
    await user.clear(
      within(groupDialog).getByLabelText("Entra group object id"),
    );
    await user.type(
      within(groupDialog).getByLabelText("Entra group object id"),
      "11111111-2222-3333-4444-555555555555",
    );
    await user.click(
      within(groupDialog).getByRole("button", { name: "Map group" }),
    );
    expect(
      await within(legal).findByText("11111111-2222-3333-4444-555555555555"),
    ).toBeInTheDocument();
  });

  it("creates a role that the approval rule editor then offers", async () => {
    const user = userEvent.setup();
    renderApp("/settings/approver-roles", USER.pet);
    await user.click(await screen.findByRole("button", { name: "New role" }));
    const dialog = await screen.findByRole("dialog", {
      name: "New approver role",
    });
    await user.type(
      within(dialog).getByLabelText("Name"),
      "Head of Procurement",
    );
    await user.click(within(dialog).getByRole("button", { name: "Save" }));
    const card = await screen.findByRole("region", {
      name: "Approver role Head of Procurement",
    });
    expect(
      within(card).getByText("Nobody: escalates to Group CFO (Rasmus Holm)"),
    ).toBeInTheDocument();

    await user.click(
      screen.getAllByRole("link", { name: "Approval rules" })[0]!,
    );
    await user.click(await screen.findByRole("button", { name: "New rule" }));
    const ruleDialog = await screen.findByRole("dialog", {
      name: "New approval rule",
    });
    const select = within(ruleDialog).getByLabelText(
      "Stage 1, approver 1: role",
    );
    expect(
      await within(select).findByRole("option", {
        name: "Head of Procurement",
      }),
    ).toBeInTheDocument();
  });
});
