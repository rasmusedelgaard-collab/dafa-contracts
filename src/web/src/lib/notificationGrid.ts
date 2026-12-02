// My settings > notification preferences: a grid of events x channels (release 5, owner item 1).
// "Select all" / "Clear all" act on one channel column, or on the whole grid, and never turn on
// a cell the administrator has switched off.
import type { UserPreferences } from '../api/types';

export type PrefEvent = UserPreferences['events'][number];
export type PrefChannel = 'email' | 'inApp';
export const PREF_CHANNELS: { key: PrefChannel; label: string }[] = [
  { key: 'email', label: 'E-mail' },
  { key: 'inApp', label: 'In the app' },
];

/** The administrator allows this channel for the event (absent = allowed, for older APIs). */
export function isAllowed(e: PrefEvent, ch: PrefChannel): boolean {
  return (ch === 'email' ? e.emailAllowed : e.inAppAllowed) !== false;
}

export function setColumn(events: PrefEvent[], ch: PrefChannel, on: boolean): PrefEvent[] {
  return events.map((e) => (isAllowed(e, ch) ? { ...e, [ch]: on } : { ...e, [ch]: false }));
}

export function setAll(events: PrefEvent[], on: boolean): PrefEvent[] {
  return PREF_CHANNELS.reduce((list, c) => setColumn(list, c.key, on), events);
}

export function setCell(events: PrefEvent[], event: string, ch: PrefChannel, on: boolean): PrefEvent[] {
  return events.map((e) => (e.event === event ? { ...e, [ch]: on && isAllowed(e, ch) } : e));
}

/** 'all' / 'none' / 'some' of the cells that can be changed; 'none' when nothing can. */
export function columnState(events: PrefEvent[], ch: PrefChannel): 'all' | 'none' | 'some' {
  const open = events.filter((e) => isAllowed(e, ch));
  const on = open.filter((e) => e[ch]).length;
  return on === 0 ? 'none' : on === open.length ? 'all' : 'some';
}

/** What is sent to the API: Teams is not used any more and always off. */
export function toPayload(events: PrefEvent[]): PrefEvent[] {
  return events.map((e) => ({ ...e, teams: false, email: e.email && isAllowed(e, 'email'), inApp: e.inApp && isAllowed(e, 'inApp') }));
}
