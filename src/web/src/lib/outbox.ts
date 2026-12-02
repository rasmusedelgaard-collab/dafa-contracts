// Notifications outbox (docs/CONTRACT_V5.md §6.3): small rules shared by the list and the message dialog.
import type { OutboxItem } from '../api/types';

/** The API sends an empty name when the recipient is not (or no longer) a user: show the address instead. */
export const recipientOf = (m: Pick<OutboxItem, 'recipientName' | 'recipientEmail'>): string => m.recipientName || m.recipientEmail || 'Unknown recipient';

/** Event filter: the notification events plus the two kinds of rows that are not one (`OutboxItem.event`). */
export const outboxEventOptions = (events: { event: string; label: string }[]): { value: string; label: string }[] => [
  ...events.map((e) => ({ value: e.event, label: e.label })),
  { value: 'Digest', label: 'Digest' },
  { value: 'Other', label: 'Other' },
];
