// Approver roles in the mock (December 2026), the same model as the API: roles maintained in
// Settings, holders set by hand or synced from Entra groups, older sources for the built-in roles
// (department heads, entity management, group functions), and escalation to a fallback role
// when nobody holds a role. Never an arbitrary administrator.
import type {
  ApprovalRule,
  ApproverRoleDef,
  ApproverRoleHolderSource,
  ApproverRoleInput,
  ApproverRoleScope,
  BuiltInApproverRole,
  Id,
} from "../types";
import { newId, type Db, type UserRec } from "./db";
import { conflict, invalid, invalidFields, notFound } from "./problems";

export interface ApproverRoleRec {
  id: Id;
  name: string;
  scope: ApproverRoleScope;
  builtIn: BuiltInApproverRole | null;
  fallbackRoleId: Id | null;
  isActive: boolean;
  order: number;
}
export interface RoleHolderRec {
  id: Id;
  roleId: Id;
  scopeId: Id | null;
  userId: Id;
  source: "Manual" | "Entra";
}
export interface RoleGroupRec {
  id: Id;
  roleId: Id;
  scopeId: Id | null;
  groupId: string;
}

/** The API's fixed ids for the built-in roles. */
export const BUILT_IN_ROLE_ID: Record<BuiltInApproverRole, Id> = {
  DepartmentHead: "a5970e00-0000-4000-8000-000000000001",
  EntityManager: "a5970e00-0000-4000-8000-000000000002",
  GroupCFO: "a5970e00-0000-4000-8000-000000000003",
  GroupCEO: "a5970e00-0000-4000-8000-000000000004",
  Legal: "a5970e00-0000-4000-8000-000000000005",
};

function defaults(): ApproverRoleRec[] {
  const id = BUILT_IN_ROLE_ID;
  return [
    {
      id: id.DepartmentHead,
      name: "Department head",
      scope: "Department",
      builtIn: "DepartmentHead",
      fallbackRoleId: id.GroupCFO,
      isActive: true,
      order: 1,
    },
    {
      id: id.EntityManager,
      name: "Entity manager",
      scope: "Entity",
      builtIn: "EntityManager",
      fallbackRoleId: id.GroupCFO,
      isActive: true,
      order: 2,
    },
    {
      id: id.GroupCFO,
      name: "Group CFO",
      scope: "Group",
      builtIn: "GroupCFO",
      fallbackRoleId: id.GroupCEO,
      isActive: true,
      order: 3,
    },
    {
      id: id.GroupCEO,
      name: "Group CEO",
      scope: "Group",
      builtIn: "GroupCEO",
      fallbackRoleId: null,
      isActive: true,
      order: 4,
    },
    {
      id: id.Legal,
      name: "Legal",
      scope: "Group",
      builtIn: "Legal",
      fallbackRoleId: id.GroupCFO,
      isActive: true,
      order: 5,
    },
  ];
}

/** The role tables, created on first use (the mock database predates them). */
export function approverRoleState(db: Db): {
  roles: ApproverRoleRec[];
  holders: RoleHolderRec[];
  groups: RoleGroupRec[];
} {
  db.approverRoles ??= defaults();
  db.approverRoleHolders ??= [];
  db.approverRoleGroups ??= [];
  return {
    roles: db.approverRoles,
    holders: db.approverRoleHolders,
    groups: db.approverRoleGroups,
  };
}

const canApprove = (u: UserRec) =>
  u.isActive && u.roles.some((r) => r === "Approver" || r === "Admin");
const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
type Slot = ApprovalRule["stages"][number]["approvers"][number];

export function createApproverRoles(db: Db) {
  const state = () => approverRoleState(db);
  const user = (id: Id | null | undefined) => db.users.find((u) => u.id === id);
  const role = (id: Id | null | undefined) =>
    state().roles.find((r) => r.id === id);
  const roleOf = (a: Slot): ApproverRoleRec | undefined =>
    a.userId
      ? undefined
      : role(
          a.roleId ??
            (a.role && a.role !== "Role" ? BUILT_IN_ROLE_ID[a.role] : null),
        );
  const scopeFor = (
    r: ApproverRoleRec,
    entityId: Id | null | undefined,
    departmentId: Id | null | undefined,
  ): Id | null =>
    r.scope === "Entity"
      ? (entityId ?? null)
      : r.scope === "Department"
        ? (departmentId ?? null)
        : null;

  /** Everyone holding a role in a scope, in priority order: manual, Entra, then the older sources. */
  function holdersOf(
    r: ApproverRoleRec,
    scopeId: Id | null,
  ): { user: UserRec; source: ApproverRoleHolderSource }[] {
    if (r.scope !== "Group" && !scopeId) return [];
    const out: { user: UserRec; source: ApproverRoleHolderSource }[] = [];
    const add = (ids: Id[], source: ApproverRoleHolderSource) => {
      const users = ids
        .map(user)
        .filter((u): u is UserRec => !!u)
        .sort((a, b) => a.name.localeCompare(b.name));
      for (const u of users)
        if (!out.some((o) => o.user.id === u.id)) out.push({ user: u, source });
    };
    const rows = state().holders.filter(
      (h) => h.roleId === r.id && h.scopeId === scopeId,
    );
    add(
      rows.filter((h) => h.source === "Manual").map((h) => h.userId),
      "Manual",
    );
    add(
      rows.filter((h) => h.source === "Entra").map((h) => h.userId),
      "Entra",
    );
    if (
      r.builtIn === "DepartmentHead" &&
      scopeId &&
      db.departmentHeads[scopeId]
    )
      add([db.departmentHeads[scopeId]], "DepartmentHeadFlag");
    if (r.builtIn === "EntityManager" && scopeId)
      add(
        db.users
          .filter((u) => u.managedEntityIds.includes(scopeId))
          .map((u) => u.id),
        "EntityManagement",
      );
    if (
      r.builtIn === "GroupCFO" ||
      r.builtIn === "GroupCEO" ||
      r.builtIn === "Legal"
    )
      add([db.roleHolders[r.builtIn]], "GroupFunction");
    return out;
  }
  const eligible = (r: ApproverRoleRec, scopeId: Id | null) =>
    r.isActive
      ? holdersOf(r, scopeId)
          .map((h) => h.user)
          .filter(canApprove)
      : [];

  /**
   * One slot for one document: the named user or the first eligible holder; nobody holds it, the
   * fallback roles in turn. `blocked` (owner, submitter) are passed over among holders and fallbacks;
   * when only blocked people hold it, the caller substitutes as before.
   */
  function resolveFor(
    a: Slot,
    entityId: Id | null | undefined,
    departmentId: Id | null | undefined,
    blocked: Set<Id> = new Set(),
  ): { userId: Id | null; label: string } {
    if (a.userId) {
      const named = user(a.userId);
      if (named?.isActive)
        return {
          userId: named.id,
          label: named.title.split(" · ")[0] || "Approver",
        };
    }
    const r = roleOf(a);
    const label = a.userId ? "Approver" : (r?.name ?? "Unknown role");
    const candidates =
      r && !a.userId ? eligible(r, scopeFor(r, entityId, departmentId)) : [];
    if (candidates.length > 0) {
      const free = candidates.find((u) => !blocked.has(u.id));
      // Only blocked holders: return the first, the caller substitutes.
      return { userId: (free ?? candidates[0])!.id, label };
    }
    const seen = new Set<Id>(r ? [r.id] : []);
    let next =
      r && !a.userId ? role(r.fallbackRoleId) : role(BUILT_IN_ROLE_ID.GroupCFO);
    while (next && !seen.has(next.id)) {
      seen.add(next.id);
      const holder = eligible(
        next,
        scopeFor(next, entityId, departmentId),
      ).find((u) => !blocked.has(u.id));
      if (holder)
        return {
          userId: holder.id,
          label: `${label} (not assigned, escalated to ${next.name})`,
        };
      next = role(next.fallbackRoleId);
    }
    return { userId: null, label };
  }

  function ruleUse(rules: ApprovalRule[]): Map<Id, number> {
    const use = new Map<Id, number>();
    for (const rule of rules) {
      const ids = new Set(
        rule.stages
          .flatMap((s) => s.approvers)
          .map((a) => roleOf(a)?.id)
          .filter((x): x is Id => !!x),
      );
      for (const id of ids) use.set(id, (use.get(id) ?? 0) + 1);
    }
    return use;
  }

  function toDef(r: ApproverRoleRec): ApproverRoleDef {
    const { holders, groups } = state();
    const scopeName = (id: Id | null) =>
      id === null
        ? null
        : ((r.scope === "Department" ? db.departments : db.entities).find(
            (x) => x.id === id,
          )?.name ?? "Unknown");
    const active: (Id | null)[] =
      r.scope === "Department"
        ? db.departments.filter((d) => d.isActive !== false).map((d) => d.id)
        : r.scope === "Entity"
          ? db.entities.filter((e) => e.isActive !== false).map((e) => e.id)
          : [null];
    const scopes: (Id | null)[] = [
      ...active,
      ...holders
        .filter(
          (h) => h.roleId === r.id && h.scopeId && !active.includes(h.scopeId),
        )
        .map((h) => h.scopeId),
    ];
    const def: ApproverRoleDef = {
      ...r,
      fallbackRoleName: role(r.fallbackRoleId)?.name ?? null,
      ruleCount: ruleUse(db.approvalRules).get(r.id) ?? 0,
      holders: [],
      groups: groups
        .filter((g) => g.roleId === r.id)
        .map((g) => ({
          id: g.id,
          scopeId: g.scopeId,
          scopeName: scopeName(g.scopeId),
          groupId: g.groupId,
        })),
      gaps: [],
    };
    for (const scopeId of [...new Set(scopes)]) {
      for (const h of holdersOf(r, scopeId)) {
        const row =
          h.source === "Manual" || h.source === "Entra"
            ? holders.find(
                (x) =>
                  x.roleId === r.id &&
                  x.scopeId === scopeId &&
                  x.userId === h.user.id,
              )
            : undefined;
        def.holders.push({
          id: row?.id ?? null,
          scopeId,
          scopeName: scopeName(scopeId),
          userId: h.user.id,
          userName: h.user.name,
          source: h.source,
          canApprove: canApprove(h.user),
        });
      }
      if (active.includes(scopeId) && eligible(r, scopeId).length === 0) {
        const probe = resolveFor(
          { userId: null, role: "Role", roleId: r.id },
          r.scope === "Entity" ? scopeId : null,
          r.scope === "Department" ? scopeId : null,
        );
        const target = probe.label.match(/escalated to (.*)\)$/)?.[1];
        def.gaps.push({
          scopeId,
          scopeName: scopeName(scopeId),
          escalatesTo:
            probe.userId && target
              ? `${target} (${user(probe.userId)?.name ?? ""})`
              : null,
        });
      }
    }
    return def;
  }

  const list = () =>
    [...state().roles]
      .sort((a, b) => a.order - b.order || a.name.localeCompare(b.name))
      .map(toDef);
  const find = (id: Id) => {
    const r = role(id);
    if (!r) throw notFound("Approver role");
    return r;
  };

  function apply(
    r: ApproverRoleRec,
    input: ApproverRoleInput,
    isNew: boolean,
  ): void {
    const errors: Record<string, string[]> = {};
    const name = input.name?.trim() ?? "";
    if (!name) errors.name = ["Name is required."];
    else if (name.length > 100) errors.name = ["Use at most 100 characters."];
    else if (
      state().roles.some(
        (x) => x.id !== r.id && x.name.toLowerCase() === name.toLowerCase(),
      )
    )
      errors.name = ["Another approver role has this name."];
    let scope = r.scope;
    if (!r.builtIn) {
      if (!["Group", "Entity", "Department"].includes(input.scope))
        errors.scope = ["Choose Group, Entity or Department."];
      else if (
        !isNew &&
        input.scope !== r.scope &&
        state().holders.some((h) => h.roleId === r.id)
      )
        errors.scope = [
          "Remove the holders before changing where the role is held.",
        ];
      else scope = input.scope;
    } else if (input.isActive === false)
      errors.isActive = ["Built-in roles cannot be deactivated."];
    if (input.fallbackRoleId) {
      if (input.fallbackRoleId === r.id)
        errors.fallbackRoleId = ["A role cannot fall back to itself."];
      else if (!role(input.fallbackRoleId))
        errors.fallbackRoleId = ["The fallback role does not exist."];
      else {
        const seen = new Set<Id>([r.id]);
        let next = role(input.fallbackRoleId);
        while (next) {
          if (seen.has(next.id)) {
            errors.fallbackRoleId = [
              `This fallback would make a loop (${next.name} already falls back to this role).`,
            ];
            break;
          }
          seen.add(next.id);
          next = role(next.fallbackRoleId);
        }
      }
    }
    if (Object.keys(errors).length > 0) throw invalidFields(errors);
    r.name = name;
    r.scope = scope;
    r.fallbackRoleId = input.fallbackRoleId ?? null;
    r.isActive = r.builtIn ? true : (input.isActive ?? true);
  }

  function checkScope(r: ApproverRoleRec, scopeId: Id | null): string | null {
    if (r.scope === "Group")
      return scopeId
        ? "This role is held group-wide; leave the department or entity empty."
        : null;
    const list = r.scope === "Department" ? db.departments : db.entities;
    return scopeId && list.some((x) => x.id === scopeId)
      ? null
      : r.scope === "Department"
        ? "Choose the department."
        : "Choose the legal entity.";
  }

  /** As the API answers: every role slot carries its role id; built-in roles keep their kind, others are 'Role'. */
  function normalizeRule<T extends Pick<ApprovalRule, "stages">>(rule: T): T {
    return {
      ...rule,
      stages: rule.stages.map((s) => ({
        ...s,
        approvers: s.approvers.map((a) => {
          if (a.userId) return { userId: a.userId, role: null, roleId: null };
          const r = roleOf(a);
          if (!r)
            throw invalid(
              "The approver role no longer exists. Choose another.",
              { stages: ["Unknown role"] },
            );
          return { userId: null, role: r.builtIn ?? "Role", roleId: r.id };
        }),
      })),
    };
  }

  return {
    roleOf,
    normalizeRule,
    resolveFor,
    list,
    create(input: ApproverRoleInput): ApproverRoleDef {
      const r: ApproverRoleRec = {
        id: newId(),
        name: "",
        scope: "Group",
        builtIn: null,
        fallbackRoleId: null,
        isActive: true,
        order: Math.max(0, ...state().roles.map((x) => x.order)) + 1,
      };
      apply(r, input, true);
      state().roles.push(r);
      return toDef(r);
    },
    update(id: Id, input: ApproverRoleInput): ApproverRoleDef {
      const r = find(id);
      const copy = { ...r };
      apply(copy, input, false);
      Object.assign(r, copy);
      return toDef(r);
    },
    remove(id: Id): string {
      const r = find(id);
      if (r.builtIn)
        throw conflict(
          "Built-in approver roles cannot be deleted. Rename it or leave it unused.",
        );
      const usedBy = db.approvalRules
        .filter((rule) =>
          rule.stages.some((s) => s.approvers.some((a) => a.roleId === id)),
        )
        .map((rule) => rule.name);
      if (usedBy.length > 0)
        throw conflict(
          `The role is used by the approval rule${usedBy.length === 1 ? "" : "s"} ${usedBy.join(", ")}. Change the rule first.`,
          "in-use",
        );
      const dependants = state()
        .roles.filter((x) => x.fallbackRoleId === id)
        .map((x) => x.name);
      if (dependants.length > 0)
        throw conflict(
          `This role is the fallback of ${dependants.join(", ")}. Choose another fallback there first.`,
          "in-use",
        );
      const s = state();
      db.approverRoles = s.roles.filter((x) => x.id !== id);
      db.approverRoleHolders = s.holders.filter((h) => h.roleId !== id);
      db.approverRoleGroups = s.groups.filter((g) => g.roleId !== id);
      return r.name;
    },
    addHolder(
      roleId: Id,
      input: { userId: Id; scopeId: Id | null },
    ): { def: ApproverRoleDef; text: string } {
      const r = find(roleId);
      const errors: Record<string, string[]> = {};
      const scopeError = checkScope(r, input.scopeId ?? null);
      if (scopeError) errors.scopeId = [scopeError];
      const u = user(input.userId);
      if (!u) errors.userId = ["Choose a person."];
      else if (!u.isActive) errors.userId = [`${u.name} is inactive.`];
      else if (!canApprove(u))
        errors.userId = [
          `${u.name} needs the Approver role (Settings > Users) to approve.`,
        ];
      if (Object.keys(errors).length > 0) throw invalidFields(errors);
      const scopeId = input.scopeId ?? null;
      const existing = state().holders.find(
        (h) =>
          h.roleId === roleId && h.scopeId === scopeId && h.userId === u!.id,
      );
      if (existing?.source === "Manual")
        throw conflict(`${u!.name} already holds this role here.`, "duplicate");
      if (existing) existing.source = "Manual";
      else
        state().holders.push({
          id: newId(),
          roleId,
          scopeId,
          userId: u!.id,
          source: "Manual",
        });
      return {
        def: toDef(r),
        text: `${u!.name} now holds the approver role ${r.name}`,
      };
    },
    removeHolder(
      roleId: Id,
      holderId: Id,
    ): { def: ApproverRoleDef; text: string } {
      const r = find(roleId);
      const h = state().holders.find(
        (x) => x.id === holderId && x.roleId === roleId,
      );
      if (!h) throw notFound("Holder");
      if (h.source === "Entra")
        throw conflict(
          "This person holds the role through a mapped Entra group. Remove them from the group in Entra, or remove the group mapping.",
        );
      db.approverRoleHolders = state().holders.filter((x) => x !== h);
      return {
        def: toDef(r),
        text: `${user(h.userId)?.name ?? "Unknown user"} no longer holds the approver role ${r.name}`,
      };
    },
    addGroup(
      roleId: Id,
      input: { groupId: string; scopeId: Id | null },
    ): { def: ApproverRoleDef; text: string } {
      const r = find(roleId);
      const errors: Record<string, string[]> = {};
      const scopeError = checkScope(r, input.scopeId ?? null);
      if (scopeError) errors.scopeId = [scopeError];
      const groupId = (input.groupId ?? "").trim().toLowerCase();
      if (!GUID.test(groupId))
        errors.groupId = ["The Entra group object id (a GUID)."];
      if (Object.keys(errors).length === 1)
        throw invalid(Object.values(errors)[0]![0]!, errors);
      if (Object.keys(errors).length > 1) throw invalidFields(errors);
      const scopeId = input.scopeId ?? null;
      if (
        state().groups.some(
          (g) =>
            g.roleId === roleId &&
            g.scopeId === scopeId &&
            g.groupId === groupId,
        )
      )
        throw conflict("This group is already mapped here.", "duplicate");
      state().groups.push({ id: newId(), roleId, scopeId, groupId });
      return {
        def: toDef(r),
        text: `Entra group ${groupId} mapped to the approver role ${r.name}`,
      };
    },
    removeGroup(
      roleId: Id,
      mappingId: Id,
    ): { def: ApproverRoleDef; text: string } {
      const r = find(roleId);
      const g = state().groups.find(
        (x) => x.id === mappingId && x.roleId === roleId,
      );
      if (!g) throw notFound("Group mapping");
      db.approverRoleGroups = state().groups.filter((x) => x !== g);
      if (
        !state().groups.some(
          (x) => x.roleId === roleId && x.scopeId === g.scopeId,
        )
      ) {
        db.approverRoleHolders = state().holders.filter(
          (h) =>
            !(
              h.roleId === roleId &&
              h.scopeId === g.scopeId &&
              h.source === "Entra"
            ),
        );
      }
      return {
        def: toDef(r),
        text: `Entra group ${g.groupId} no longer maps to the approver role ${r.name}`,
      };
    },
  };
}
