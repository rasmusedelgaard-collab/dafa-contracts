// Approver roles (December 2026): the roles approval rules name, who holds each one, and where
// nobody does. Holders are set here by hand or come from a mapped Entra group (synced daily).
// A role nobody holds escalates to its fallback role; with no fallback the document cannot be submitted.
import { useState } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { qk, useApi, useLookups } from "../../app/context";
import type {
  ApproverRoleDef,
  ApproverRoleHolder,
  ApproverRoleInput,
  ApproverRoleScope,
  Id,
} from "../../api/types";
import {
  Button,
  Card,
  EmptyState,
  ErrorState,
  Field,
  Modal,
  Pill,
  Select,
  SkeletonRows,
  TextInput,
  useToast,
} from "../../components";
import { PersonPicker } from "../../features/Pickers";
import { plural } from "../../lib/format";
import { ConfirmDelete, SectionHead } from "./common";
import { problemErrors } from "./Reference";

const SCOPE_LABEL: Record<ApproverRoleScope, string> = {
  Group: "Group-wide",
  Entity: "Per legal entity",
  Department: "Per department",
};
const SOURCE_LABEL: Record<ApproverRoleHolder["source"], string> = {
  Manual: "Set here",
  Entra: "Entra group",
  DepartmentHeadFlag: "Department head (older setting)",
  EntityManagement: "Entity management (Users)",
  GroupFunction: "Group function (older setting)",
};
const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

function useRolesChanged() {
  const client = useQueryClient();
  return () =>
    Promise.all([
      client.invalidateQueries({ queryKey: qk.admin("approver-roles") }),
      client.invalidateQueries({ queryKey: qk.admin("approval-rules") }),
      client.invalidateQueries({ queryKey: qk.admin("audit") }),
      client.invalidateQueries({ queryKey: qk.approvals }),
      client.invalidateQueries({ queryKey: qk.me }),
    ]);
}

/** The departments or legal entities a scoped role is held in. */
function useScopes(scope: ApproverRoleScope): { id: Id; name: string }[] {
  const lookups = useLookups();
  if (scope === "Department") return lookups.departments;
  if (scope === "Entity") return lookups.entities;
  return [];
}

function RoleDialog({
  role,
  roles,
  onClose,
}: {
  role: ApproverRoleDef | null;
  roles: ApproverRoleDef[];
  onClose: () => void;
}) {
  const api = useApi();
  const toast = useToast();
  const changed = useRolesChanged();
  const [d, setD] = useState<ApproverRoleInput>(
    role
      ? {
          name: role.name,
          scope: role.scope,
          fallbackRoleId: role.fallbackRoleId,
          isActive: role.isActive,
        }
      : {
          name: "",
          scope: "Group",
          fallbackRoleId:
            roles.find((r) => r.builtIn === "GroupCFO")?.id ?? null,
          isActive: true,
        },
  );
  const [errors, setErrors] = useState<Record<string, string>>({});
  const save = useMutation({
    mutationFn: () =>
      role
        ? api.admin.updateApproverRole(role.id, d)
        : api.admin.createApproverRole(d),
    onSuccess: async (saved) => {
      await changed();
      toast.show(role ? `Saved "${saved.name}"` : `Added "${saved.name}"`);
      onClose();
    },
    onError: (e) => {
      setErrors(problemErrors(e));
      toast.error(e);
    },
  });
  const submit = () => {
    const found: Record<string, string> = {};
    if (!d.name.trim()) found.name = "Enter a name";
    setErrors(found);
    if (!Object.keys(found).length) save.mutate();
  };
  const builtIn = !!role?.builtIn;
  return (
    <Modal
      title={role ? `Edit "${role.name}"` : "New approver role"}
      subtitle="Approval rules name roles. Who holds a role is set on this page or comes from an Entra group."
      onClose={onClose}
      onSubmit={submit}
      footer={
        <>
          <Button variant="secondary" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" loading={save.isPending}>
            Save
          </Button>
        </>
      }
    >
      <div className="stack" style={{ gap: 14 }}>
        <Field
          label="Name"
          error={errors.name}
          hint="Shown in approval rules and on each approval step, for example Head of Procurement."
        >
          {(p) => (
            <TextInput
              {...p}
              data-autofocus=""
              maxLength={100}
              value={d.name}
              onChange={(e) => setD({ ...d, name: e.target.value })}
            />
          )}
        </Field>
        <Field
          label="Held"
          error={errors.scope}
          hint={
            builtIn
              ? "Fixed for built-in roles."
              : "Group-wide: one set of holders. Per department or legal entity: holders for each, taken from the document."
          }
        >
          {(p) => (
            <Select
              {...p}
              disabled={builtIn}
              value={d.scope}
              onChange={(e) =>
                setD({ ...d, scope: e.target.value as ApproverRoleScope })
              }
              options={(["Group", "Department", "Entity"] as const).map(
                (s) => ({ value: s, label: SCOPE_LABEL[s] }),
              )}
            />
          )}
        </Field>
        <Field
          label="When nobody holds it"
          error={errors.fallbackRoleId}
          hint="The step escalates to this role, and the step shows that it did. With no fallback, the document cannot be submitted until the role is filled."
        >
          {(p) => (
            <Select
              {...p}
              value={d.fallbackRoleId ?? ""}
              onChange={(e) =>
                setD({ ...d, fallbackRoleId: e.target.value || null })
              }
              options={[
                { value: "", label: "No fallback: stop the submission" },
                ...roles
                  .filter((r) => r.id !== role?.id)
                  .map((r) => ({
                    value: r.id,
                    label: `Escalate to ${r.name}`,
                  })),
              ]}
            />
          )}
        </Field>
        {builtIn ? null : (
          <label className="check">
            <input
              type="checkbox"
              checked={d.isActive !== false}
              onChange={(e) => setD({ ...d, isActive: e.target.checked })}
            />
            Active (offered in approval rules; an inactive role escalates to its
            fallback)
          </label>
        )}
      </div>
    </Modal>
  );
}

function HolderDialog({
  role,
  scopeId,
  onClose,
}: {
  role: ApproverRoleDef;
  scopeId: Id | null;
  onClose: () => void;
}) {
  const api = useApi();
  const toast = useToast();
  const changed = useRolesChanged();
  const scopes = useScopes(role.scope);
  const [scope, setScope] = useState<Id | "">(scopeId ?? "");
  const [userId, setUserId] = useState<Id | null>(null);
  const [errors, setErrors] = useState<Record<string, string>>({});
  const save = useMutation({
    mutationFn: () =>
      api.admin.addApproverRoleHolder(role.id, {
        userId: userId as Id,
        scopeId: role.scope === "Group" ? null : scope || null,
      }),
    onSuccess: async () => {
      await changed();
      toast.show(`Added a holder to "${role.name}"`);
      onClose();
    },
    onError: (e) => {
      setErrors(problemErrors(e));
      toast.error(e);
    },
  });
  const submit = () => {
    const found: Record<string, string> = {};
    if (role.scope !== "Group" && !scope)
      found.scopeId =
        role.scope === "Department"
          ? "Choose the department"
          : "Choose the legal entity";
    if (!userId) found.userId = "Choose a person";
    setErrors(found);
    if (!Object.keys(found).length) save.mutate();
  };
  return (
    <Modal
      title={`Add a holder to "${role.name}"`}
      onClose={onClose}
      onSubmit={submit}
      footer={
        <>
          <Button variant="secondary" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" loading={save.isPending}>
            Add
          </Button>
        </>
      }
    >
      <div className="stack" style={{ gap: 14 }}>
        {role.scope === "Group" ? null : (
          <Field
            label={role.scope === "Department" ? "Department" : "Legal entity"}
            error={errors.scopeId}
          >
            {(p) => (
              <Select
                {...p}
                value={scope}
                placeholder="Choose"
                onChange={(e) => setScope(e.target.value)}
                options={scopes.map((s) => ({ value: s.id, label: s.name }))}
              />
            )}
          </Field>
        )}
        <Field
          label="Person"
          error={errors.userId}
          hint="Only people with the Approver or Admin role can hold an approver role."
        >
          {(p) => (
            <PersonPicker
              {...p}
              ariaLabel="Person"
              value={userId}
              onChange={setUserId}
              filter={(u) =>
                !u.roles ||
                u.roles.some((r) => r === "Approver" || r === "Admin")
              }
            />
          )}
        </Field>
        <p className="caption">
          If several people hold the role, the first in the list gets the step;
          the next one takes it when the first owns or submitted the document.
          Anyone can delegate a step.
        </p>
      </div>
    </Modal>
  );
}

function GroupDialog({
  role,
  scopeId,
  onClose,
}: {
  role: ApproverRoleDef;
  scopeId: Id | null;
  onClose: () => void;
}) {
  const api = useApi();
  const toast = useToast();
  const changed = useRolesChanged();
  const scopes = useScopes(role.scope);
  const [scope, setScope] = useState<Id | "">(scopeId ?? "");
  const [groupId, setGroupId] = useState("");
  const [errors, setErrors] = useState<Record<string, string>>({});
  const save = useMutation({
    mutationFn: () =>
      api.admin.addApproverRoleGroup(role.id, {
        groupId: groupId.trim(),
        scopeId: role.scope === "Group" ? null : scope || null,
      }),
    onSuccess: async () => {
      await changed();
      toast.show(`Mapped an Entra group to "${role.name}"`);
      onClose();
    },
    onError: (e) => {
      setErrors(problemErrors(e));
      toast.error(e);
    },
  });
  const submit = () => {
    const found: Record<string, string> = {};
    if (role.scope !== "Group" && !scope)
      found.scopeId =
        role.scope === "Department"
          ? "Choose the department"
          : "Choose the legal entity";
    if (!GUID.test(groupId.trim()))
      found.groupId = "The Entra group object id (a GUID)";
    setErrors(found);
    if (!Object.keys(found).length) save.mutate();
  };
  return (
    <Modal
      title={`Map an Entra group to "${role.name}"`}
      subtitle="The members of the group hold the role. The directory sync updates them every night; people set here by hand are kept."
      onClose={onClose}
      onSubmit={submit}
      footer={
        <>
          <Button variant="secondary" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" loading={save.isPending}>
            Map group
          </Button>
        </>
      }
    >
      <div className="stack" style={{ gap: 14 }}>
        {role.scope === "Group" ? null : (
          <Field
            label={role.scope === "Department" ? "Department" : "Legal entity"}
            error={errors.scopeId}
          >
            {(p) => (
              <Select
                {...p}
                value={scope}
                placeholder="Choose"
                onChange={(e) => setScope(e.target.value)}
                options={scopes.map((s) => ({ value: s.id, label: s.name }))}
              />
            )}
          </Field>
        )}
        <Field
          label="Entra group object id"
          error={errors.groupId}
          hint="In Entra admin center: Groups, open the group, Object ID. Use a security group, e.g. one per role."
        >
          {(p) => (
            <TextInput
              {...p}
              className="mono"
              value={groupId}
              placeholder="6f1a2b3c-…"
              onChange={(e) => setGroupId(e.target.value)}
            />
          )}
        </Field>
      </div>
    </Modal>
  );
}

function RoleCard({
  role,
  onEdit,
  onDelete,
}: {
  role: ApproverRoleDef;
  onEdit: () => void;
  onDelete: () => void;
}) {
  const api = useApi();
  const toast = useToast();
  const changed = useRolesChanged();
  const scopes = useScopes(role.scope);
  const [adding, setAdding] = useState<{
    kind: "holder" | "group";
    scopeId: Id | null;
  } | null>(null);
  const removeHolder = useMutation({
    mutationFn: (h: ApproverRoleHolder) =>
      api.admin.removeApproverRoleHolder(role.id, h.id as Id),
    onSuccess: async (_d, h) => {
      await changed();
      toast.show(`${h.userName} no longer holds "${role.name}"`);
    },
    onError: (e) => toast.error(e),
  });
  const removeGroup = useMutation({
    mutationFn: (mappingId: Id) =>
      api.admin.removeApproverRoleGroup(role.id, mappingId),
    onSuccess: async () => {
      await changed();
      toast.show("Group mapping removed");
    },
    onError: (e) => toast.error(e),
  });

  const rows: { id: Id | null; name: string }[] =
    role.scope === "Group"
      ? [{ id: null, name: "Whole group" }]
      : [
          ...scopes,
          ...role.holders
            .filter((h) => h.scopeId && !scopes.some((s) => s.id === h.scopeId))
            .map((h) => ({
              id: h.scopeId as Id,
              name: h.scopeName ?? "Unknown",
            })),
        ].filter((r, i, all) => all.findIndex((x) => x.id === r.id) === i);
  const fallback = role.fallbackRoleName
    ? `escalates to ${role.fallbackRoleName}`
    : "no fallback: submission stops";
  const blocked = role.gaps.filter((g) => !g.escalatesTo).length;

  return (
    <Card
      pad
      className="stack"
      style={{ gap: 12 }}
      aria-label={`Approver role ${role.name}`}
    >
      <div
        className="row-flex"
        style={{ gap: 8, flexWrap: "wrap", alignItems: "center" }}
      >
        <strong>{role.name}</strong>
        <Pill tone="blue" small>
          {SCOPE_LABEL[role.scope]}
        </Pill>
        {role.builtIn ? (
          <Pill tone="gray" small>
            Built-in
          </Pill>
        ) : null}
        {role.isActive ? null : (
          <Pill tone="gray" small>
            Inactive
          </Pill>
        )}
        {role.gaps.length > 0 ? (
          <Pill tone={blocked > 0 ? "red" : "amber"} small>
            {role.scope === "Group"
              ? "Nobody holds it"
              : `${plural(role.gaps.length, role.scope === "Department" ? "department" : "entity", role.scope === "Department" ? "departments" : "entities")} without a holder`}
          </Pill>
        ) : null}
        <div className="spacer" />
        <Button
          variant="ghost"
          size="sm"
          icon="edit"
          onClick={onEdit}
          aria-label={`Edit role ${role.name}`}
        >
          Edit
        </Button>
        {role.builtIn ? null : (
          <Button
            variant="ghost"
            size="sm"
            icon="trash"
            iconOnly
            onClick={onDelete}
            aria-label={`Delete role ${role.name}`}
          />
        )}
      </div>
      <span className="caption">
        Used in {plural(role.ruleCount, "approval rule")} · when nobody holds
        it, {fallback}
      </span>
      <div className="table-wrap">
        <table className="table" aria-label={`Holders of ${role.name}`}>
          <thead>
            <tr>
              <th scope="col">
                {role.scope === "Group"
                  ? "Scope"
                  : role.scope === "Department"
                    ? "Department"
                    : "Legal entity"}
              </th>
              <th scope="col">Held by</th>
              <th scope="col">Entra groups</th>
              <th scope="col" className="num">
                <span className="sr-only">Actions</span>
              </th>
            </tr>
          </thead>
          <tbody>
            {rows.map((row) => {
              const holders = role.holders.filter((h) => h.scopeId === row.id);
              const groups = role.groups.filter((g) => g.scopeId === row.id);
              const gap = role.gaps.find((g) => g.scopeId === row.id);
              return (
                <tr key={row.id ?? "group"}>
                  <td>{row.name}</td>
                  <td>
                    <div className="stack" style={{ gap: 4 }}>
                      {holders.map((h) => (
                        <span
                          key={h.userId}
                          className="row-flex"
                          style={{
                            gap: 6,
                            alignItems: "center",
                            flexWrap: "wrap",
                          }}
                        >
                          <span>{h.userName}</span>
                          <span className="caption">
                            {SOURCE_LABEL[h.source]}
                          </span>
                          {h.canApprove ? null : (
                            <Pill tone="amber" small>
                              Skipped: not an approver
                            </Pill>
                          )}
                          {h.source === "Manual" && h.id ? (
                            <Button
                              variant="ghost"
                              size="sm"
                              icon="x"
                              iconOnly
                              loading={
                                removeHolder.isPending &&
                                removeHolder.variables?.id === h.id
                              }
                              onClick={() => removeHolder.mutate(h)}
                              aria-label={`Remove ${h.userName} from ${role.name}${row.id ? ` for ${row.name}` : ""}`}
                            />
                          ) : null}
                        </span>
                      ))}
                      {gap ? (
                        <span
                          className={
                            gap.escalatesTo ? "caption" : "field__error"
                          }
                        >
                          {gap.escalatesTo
                            ? `Nobody: escalates to ${gap.escalatesTo}`
                            : "Nobody, and no fallback: documents cannot be submitted"}
                        </span>
                      ) : null}
                    </div>
                  </td>
                  <td>
                    <div className="stack" style={{ gap: 4 }}>
                      {groups.map((g) => (
                        <span
                          key={g.id}
                          className="row-flex"
                          style={{ gap: 6, alignItems: "center" }}
                        >
                          <span className="mono caption">{g.groupId}</span>
                          <Button
                            variant="ghost"
                            size="sm"
                            icon="x"
                            iconOnly
                            onClick={() => removeGroup.mutate(g.id)}
                            aria-label={`Remove group ${g.groupId} from ${role.name}`}
                          />
                        </span>
                      ))}
                      {groups.length === 0 ? (
                        <span className="caption">–</span>
                      ) : null}
                    </div>
                  </td>
                  <td className="num" style={{ whiteSpace: "nowrap" }}>
                    <span
                      className="row-flex"
                      style={{
                        gap: 4,
                        justifyContent: "flex-end",
                        flexWrap: "nowrap",
                      }}
                    >
                      <Button
                        variant="ghost"
                        size="sm"
                        icon="plus"
                        onClick={() =>
                          setAdding({ kind: "holder", scopeId: row.id })
                        }
                        aria-label={`Add a person to ${role.name}${row.id ? ` for ${row.name}` : ""}`}
                      >
                        Person
                      </Button>
                      <Button
                        variant="ghost"
                        size="sm"
                        icon="plus"
                        onClick={() =>
                          setAdding({ kind: "group", scopeId: row.id })
                        }
                        aria-label={`Map an Entra group to ${role.name}${row.id ? ` for ${row.name}` : ""}`}
                      >
                        Group
                      </Button>
                    </span>
                  </td>
                </tr>
              );
            })}
          </tbody>
        </table>
      </div>
      {adding?.kind === "holder" ? (
        <HolderDialog
          role={role}
          scopeId={adding.scopeId}
          onClose={() => setAdding(null)}
        />
      ) : null}
      {adding?.kind === "group" ? (
        <GroupDialog
          role={role}
          scopeId={adding.scopeId}
          onClose={() => setAdding(null)}
        />
      ) : null}
    </Card>
  );
}

export function ApproverRolesAdmin() {
  const api = useApi();
  const toast = useToast();
  const changed = useRolesChanged();
  const q = useQuery({
    queryKey: qk.admin("approver-roles"),
    queryFn: () => api.admin.getApproverRoles(),
  });
  const [editing, setEditing] = useState<ApproverRoleDef | "new" | null>(null);
  const [deleting, setDeleting] = useState<ApproverRoleDef | null>(null);
  const remove = useMutation({
    mutationFn: (r: ApproverRoleDef) => api.admin.deleteApproverRole(r.id),
    onSuccess: async (_d, r) => {
      await changed();
      setDeleting(null);
      toast.show(`Deleted "${r.name}"`);
    },
    onError: (e) => {
      setDeleting(null);
      toast.error(e);
    },
  });
  const roles = q.data ?? [];
  const blocked = roles.filter(
    (r) => r.ruleCount > 0 && r.gaps.some((g) => !g.escalatesTo),
  );

  return (
    <>
      <SectionHead
        title="Approver roles"
        text="The roles approval rules name, and who holds each one. Add people here or map an Entra group (synced every night). When nobody holds a role for a document, the step escalates to the role's fallback and says so; it never goes to an arbitrary administrator."
        action={
          <Button icon="plus" onClick={() => setEditing("new")}>
            New role
          </Button>
        }
      />
      {blocked.length > 0 ? (
        <p className="error-summary" role="alert">
          {blocked.map((r) => r.name).join(", ")}: some documents cannot be
          submitted, because nobody holds the role and it has no fallback that
          is filled.
        </p>
      ) : null}
      {q.isLoading ? (
        <Card clip>
          <SkeletonRows rows={5} label="Loading approver roles" />
        </Card>
      ) : q.isError ? (
        <Card clip>
          <ErrorState
            text="The approver roles could not be loaded."
            onRetry={() => void q.refetch()}
          />
        </Card>
      ) : roles.length === 0 ? (
        <Card clip>
          <EmptyState
            compact
            title="No approver roles"
            text="Add a role to use it in approval rules."
          />
        </Card>
      ) : (
        <div className="stack" style={{ gap: 14 }}>
          {roles.map((r) => (
            <RoleCard
              key={r.id}
              role={r}
              onEdit={() => setEditing(r)}
              onDelete={() => setDeleting(r)}
            />
          ))}
        </div>
      )}
      {editing ? (
        <RoleDialog
          role={editing === "new" ? null : editing}
          roles={roles}
          onClose={() => setEditing(null)}
        />
      ) : null}
      {deleting ? (
        <ConfirmDelete
          title={`Delete "${deleting.name}"?`}
          text={
            deleting.ruleCount > 0
              ? `It is used in ${plural(deleting.ruleCount, "approval rule")}; change those rules first.`
              : "Its holders and group mappings are removed as well. Steps already created keep their label."
          }
          pending={remove.isPending}
          onConfirm={() => remove.mutate(deleting)}
          onClose={() => setDeleting(null)}
        />
      ) : null}
    </>
  );
}
