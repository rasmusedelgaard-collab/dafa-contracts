import type { ContractSide, CounterpartyKind, NamedRefV3 } from '../api/types';
import type { Tone } from './format';

/** December 2026, customer contracts: labels for the side of a contract type. */
export const SIDE_LABEL: Record<ContractSide, string> = {
  Buy: 'Buy side',
  Sell: 'Sell side',
  Neutral: 'Neutral',
};

export const SIDE_HINT: Record<ContractSide, string> = {
  Buy: 'Supplier contracts: counted as spend',
  Sell: 'Customer contracts: counted as revenue',
  Neutral: 'Neither (NDA, corporate, R&D, other)',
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
