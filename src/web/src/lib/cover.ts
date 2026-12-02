// Vacation cover rules (docs/CONTRACT_V5.md §2), shared by the forms and the mock API so the
// demo and the real API refuse the same things.
import type { CoverState, Id, Role } from '../api/types';

export interface CoverPeriod {
  from: string;
  to: string;
}
export interface CoverPerson {
  id: Id;
  name: string;
  isActive?: boolean;
  roles?: Role[];
  departmentIds: Id[];
  entityId?: Id | null;
}
export interface CoverManager {
  id: Id;
  roles: Role[];
  headOfDepartmentIds?: Id[];
  managedEntityIds: Id[];
}

export const COVER_MAX_DAYS = 366;
const ISO = /^\d{4}-\d{2}-\d{2}$/;
const days = (from: string, to: string) => Math.round((Date.parse(`${to}T00:00:00Z`) - Date.parse(`${from}T00:00:00Z`)) / 86_400_000);

export function coverState(c: CoverPeriod, today: string): CoverState {
  return c.to < today ? 'Past' : c.from > today ? 'Upcoming' : 'Current';
}

/** Inclusive periods that share at least one day. */
export function coversOverlap(a: CoverPeriod, b: CoverPeriod): boolean {
  return a.from <= b.to && b.from <= a.to;
}

/** A deputy can take over approvals only with role Approver or Admin, and only while active. */
export function canApprove(p: Pick<CoverPerson, 'roles' | 'isActive'> | undefined): boolean {
  return !!p && p.isActive !== false && !!p.roles?.some((r) => r === 'Approver' || r === 'Admin');
}

/** Self; department head for the members; entity manager for people of that entity; Admin for all. */
export function canManageCoverFor(manager: CoverManager, person: Pick<CoverPerson, 'id' | 'departmentIds' | 'entityId'>): boolean {
  if (manager.id === person.id) return true;
  if (manager.roles.includes('Admin')) return true;
  if ((manager.headOfDepartmentIds ?? []).some((d) => person.departmentIds.includes(d))) return true;
  return !!person.entityId && manager.managedEntityIds.includes(person.entityId);
}

/**
 * The API refuses a deputy chain that leads back to the person in the same period (A is covered
 * by B while B is covered by A, directly or through others). Returns the id of the person in the
 * chain whose cover closes the loop, or null. `others` are the other covers (not the one edited).
 */
export function coverCycle(cover: CoverPeriod & { userId: Id; deputyId: Id }, others: (CoverPeriod & { userId: Id; deputyId: Id })[]): Id | null {
  const visited = new Set<Id>([cover.userId]);
  let current = cover.deputyId;
  for (let hop = 0; hop < 20; hop++) {
    if (visited.has(current)) return null;
    visited.add(current);
    const at = current;
    const next = others.filter((c) => c.userId === at && coversOverlap(c, cover)).sort((a, b) => a.from.localeCompare(b.from))[0];
    if (!next) return null;
    if (next.deputyId === cover.userId) return current;
    current = next.deputyId;
  }
  return null;
}

export interface CoverDraft {
  userId: Id | null;
  deputyId: Id | null;
  from: string;
  to: string;
  note?: string | null;
}
export interface CoverCheck {
  /** Field -> sentence. Empty = may be saved. */
  errors: Partial<Record<'userId' | 'deputyId' | 'from' | 'to' | 'note', string>>;
  /** Not an error: saved, but approvals are not rerouted. */
  warning: string | null;
  /** The cover of the same person the period collides with. */
  overlap: (CoverPeriod & { id: Id }) | null;
}

export function validateCover(
  draft: CoverDraft,
  ctx: { users: CoverPerson[]; existing: (CoverPeriod & { id: Id; userId: Id })[]; today: string; editingId?: Id | null; original?: CoverPeriod | null },
): CoverCheck {
  const errors: CoverCheck['errors'] = {};
  const user = ctx.users.find((u) => u.id === draft.userId);
  const deputy = ctx.users.find((u) => u.id === draft.deputyId);
  if (!user || user.isActive === false) errors.userId = 'Choose an active user';
  if (!draft.deputyId || !deputy) errors.deputyId = 'Choose who covers';
  else if (deputy.isActive === false) errors.deputyId = 'The deputy must be an active user';
  else if (draft.deputyId === draft.userId) errors.deputyId = 'A person cannot cover for themselves';
  if (!ISO.test(draft.from)) errors.from = 'Enter the first day away';
  if (!ISO.test(draft.to)) errors.to = 'Enter the last day away';
  if (!errors.from && !errors.to) {
    const changed = !ctx.original || ctx.original.to !== draft.to;
    if (draft.to < draft.from) errors.to = 'The end date must be on or after the start date';
    else if (changed && draft.to < ctx.today) errors.to = 'The period has already ended';
    else if (days(draft.from, draft.to) + 1 > COVER_MAX_DAYS) errors.to = 'Cover can be set for at most one year at a time';
  }
  if ((draft.note ?? '').length > 200) errors.note = 'At most 200 characters';
  let overlap: CoverCheck['overlap'] = null;
  if (!errors.from && !errors.to && draft.userId) {
    overlap = ctx.existing.find((c) => c.userId === draft.userId && c.id !== ctx.editingId && coversOverlap(c, draft)) ?? null;
    if (overlap) errors.to = `${user?.name ?? 'This person'} already has cover from ${overlap.from} to ${overlap.to}`;
  }
  const warning = deputy && !errors.deputyId && !canApprove(deputy) ? `${deputy.name} cannot approve (no Approver role). Approvals will not be rerouted; they stay with ${user && user.id !== deputy.id ? user.name : 'the absent person'}.` : null;
  return { errors, warning, overlap };
}
