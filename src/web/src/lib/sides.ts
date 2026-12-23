import type { ContractSide, CounterpartyKind, NamedRefV3 } from '../api/types';
import type { Tone } from './format';

/**
 * December 2026: the side of a contract type is shown as its contract category (owner decision).
 * API values stay Buy, Sell and Neutral.
 */
export const CATEGORY_NAME = 'Document category';

export const SIDE_LABEL: Record<ContractSide, string> = {
  Buy: 'Supplier',
  Sell: 'Customer',
  Neutral: 'Other',
};

export const SIDE_HINT: Record<ContractSide, string> = {
  Buy: 'Supplier documents: counted as spend',
  Sell: 'Customer documents: counted as revenue',
  Neutral: 'Neither spend nor revenue (NDA, property lease, bank, insurance, corporate, IP)',
};

export const SIDE_TONE: Record<ContractSide, Tone> = {
  Buy: 'blue',
  Sell: 'green',
  Neutral: 'gray',
};

export const SIDES: ContractSide[] = ['Buy', 'Sell', 'Neutral'];

export const SIDE_OPTIONS = SIDES.map((s) => ({ value: s, label: SIDE_LABEL[s] }));

/** The side of a contract type; a type without one (older data) is buy side. */
export function sideOf(type: Pick<NamedRefV3, 'side'> | undefined | null): ContractSide {
  return type?.side ?? 'Buy';
}

/** The contract types in the chosen categories (all when none is chosen). */
export function typesInCategories<T extends Pick<NamedRefV3, 'side'>>(types: T[], sides: readonly string[] | string | undefined | null): T[] {
  const chosen = (Array.isArray(sides) ? sides : sides ? [sides] : []).filter(Boolean);
  if (!chosen.length) return types;
  return types.filter((t) => chosen.includes(sideOf(t)));
}

/** Select options for contract types; a type that is no longer offered is marked, because documents can still have it. */
export function typeOptions(types: readonly Pick<NamedRefV3, 'id' | 'name' | 'isActive'>[]): { value: string; label: string }[] {
  return types.map((t) => ({ value: t.id, label: t.isActive === false ? `${t.name} (inactive)` : t.name }));
}

/** Keeps only the chosen types that belong to the chosen categories. */
export function keepTypesInCategories(types: readonly NamedRefV3[], typeIds: readonly string[], sides: readonly string[] | string | undefined | null): string[] {
  const allowed = new Set(typesInCategories([...types], sides).map((t) => t.id));
  return typeIds.filter((id) => allowed.has(id));
}

export const COUNTERPARTY_KIND_LABEL: Record<CounterpartyKind, string> = {
  Supplier: 'Supplier',
  Customer: 'Customer',
  CustomerAndSupplier: 'Customer and supplier',
  Partner: 'Partner',
  Authority: 'Authority',
  Other: 'Other',
};

export const COUNTERPARTY_KINDS: CounterpartyKind[] = ['Supplier', 'Customer', 'CustomerAndSupplier', 'Partner', 'Authority', 'Other'];

/** Customers (and records that are both) can have an ERP customer number. */
export function isCustomerKind(kind: CounterpartyKind | undefined | null): boolean {
  return kind === 'Customer' || kind === 'CustomerAndSupplier';
}
