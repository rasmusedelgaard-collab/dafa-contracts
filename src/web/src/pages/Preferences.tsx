/* eslint-disable react-refresh/only-export-components */
import { useEffect, useRef, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { qk, useApi, useLookups, useMe } from '../app/context';
import type { ThemePreference, DigestFrequency, LandingPage, UserPreferences } from '../api/types';
import { Button, ButtonLink, Card, CardTitle, ErrorState, Field, Segmented, Select, SkeletonRows, useToast } from '../components';
import { MyCover } from '../features/Cover';
import { PREF_CHANNELS, columnState, isAllowed, setAll, setCell, setColumn, toPayload, type PrefChannel } from '../lib/notificationGrid';
import { applyTheme } from '../lib/theme';

const SECTIONS = [
  { id: 'appearance', label: 'Appearance' },
  { id: 'start', label: 'Start and scope' },
  { id: 'digest', label: 'Digest' },
  { id: 'notifications', label: 'Notifications' },
  { id: 'cover', label: 'Vacation cover' },
];

const MANAGER_SECTIONS = [...SECTIONS, { id: 'team', label: 'Team cover' }];

/** Tri-state checkbox for a whole channel column. */
function ColumnCheck({ state, label, onChange }: { state: 'all' | 'none' | 'some'; label: string; onChange: (on: boolean) => void }) {
  const ref = useRef<HTMLInputElement>(null);
  useEffect(() => {
    if (ref.current) ref.current.indeterminate = state === 'some';
  }, [state]);
  return <input ref={ref} type="checkbox" className="check__box" aria-label={label} checked={state === 'all'} onChange={(e) => onChange(e.target.checked)} />;
}

/** Sticky in-page navigation that highlights the section in view. */
function SubNav({ sections }: { sections: { id: string; label: string }[] }) {
  const [current, setCurrent] = useState(sections[0]?.id ?? '');
  useEffect(() => {
    // The current section is the last one whose top has passed under the sticky bar.
    const update = () => {
      let now = sections[0]?.id ?? '';
      for (const s of sections) {
        const el = document.getElementById(s.id);
        if (el && el.getBoundingClientRect().top <= 140) now = s.id;
      }
      // At the very end of the page the last section may never reach the bar.
      if (window.innerHeight + window.scrollY >= document.documentElement.scrollHeight - 4) now = sections[sections.length - 1]?.id ?? now;
      setCurrent(now);
    };
    update();
    window.addEventListener('scroll', update, { passive: true });
    window.addEventListener('resize', update);
    return () => {
      window.removeEventListener('scroll', update);
      window.removeEventListener('resize', update);
    };
  }, [sections]);
  return (
    <nav className="subnav" aria-label="Sections of my settings">
      {sections.map((s) => (
        <a
          key={s.id}
          href={`#${s.id}`}
          className={`subnav__link${current === s.id ? ' subnav__link--on' : ''}`}
          aria-current={current === s.id ? 'true' : undefined}
          onClick={(e) => {
            e.preventDefault();
            setCurrent(s.id);
            const el = document.getElementById(s.id);
            el?.scrollIntoView?.({ behavior: 'smooth', block: 'start' });
            el?.focus?.({ preventScroll: true });
          }}
        >
          {s.label}
        </a>
      ))}
    </nav>
  );
}

export const LANDING_OPTIONS: { value: LandingPage; label: string }[] = [
  { value: 'home', label: 'My work' },
  { value: 'contracts', label: 'Contracts' },
  { value: 'renewals', label: 'Renewals' },
  { value: 'approvals', label: 'Approvals' },
  { value: 'overview', label: 'Overview' },
];

/** Personal settings: notifications, digest, default entity scope and landing page. */
export function Preferences() {
  const api = useApi();
  const me = useMe();
  const lookups = useLookups();
  const toast = useToast();
  const client = useQueryClient();
  const q = useQuery({ queryKey: qk.preferences, queryFn: () => api.getPreferences() });
  const [draft, setDraft] = useState<UserPreferences | null>(null);
  useEffect(() => {
    if (q.data && !draft) setDraft(q.data);
  }, [q.data, draft]);
  const save = useMutation({
    mutationFn: (p: UserPreferences) => api.updatePreferences({ ...p, events: toPayload(p.events) }),
    onSuccess: async (p) => {
      setDraft(p);
      client.setQueryData(qk.preferences, p);
      await client.invalidateQueries({ queryKey: qk.appConfig });
      toast.show('Your settings are saved');
    },
    onError: (e) => toast.error(e),
  });

  const themeSave = useMutation({
    mutationFn: (p: UserPreferences) => api.updatePreferences(p),
    onSuccess: (p) => {
      client.setQueryData(qk.preferences, p);
      toast.show(`Theme: ${p.theme === 'dark' ? 'dark' : p.theme === 'system' ? 'follows this device' : 'light'}`);
    },
    onError: (e) => toast.error(e, 'The theme could not be saved for your account; it applies on this device.'),
  });
  const set = (patch: Partial<UserPreferences>) => setDraft((d) => (d ? { ...d, ...patch } : d));
  const setEvents = (fn: (events: UserPreferences['events']) => UserPreferences['events']) => setDraft((d) => (d ? { ...d, events: fn(d.events) } : d));
  const channelName = (ch: PrefChannel) => (ch === 'email' ? 'e-mail' : 'in the app');

  return (
    <div className="page rise" style={{ paddingTop: 10 }}>
      <div className="page-head">
        <div className="page-head__text">
          <h1 className="h1">My settings</h1>
          <span className="page-sub">
            {me.name} · {me.email}
          </span>
        </div>
        <div className="spacer" />
        <Button loading={save.isPending} disabled={!draft} onClick={() => draft && save.mutate(draft)}>
          Save changes
        </Button>
      </div>
      {q.isError ? (
        <Card>
          <ErrorState onRetry={() => void q.refetch()} />
        </Card>
      ) : !draft ? (
        <Card>
          <SkeletonRows rows={6} label="Loading your settings" />
        </Card>
      ) : (
        <>
          <SubNav sections={me.canManageTeamCover ? MANAGER_SECTIONS : SECTIONS} />
          <div className="settings-grid prefs">
            <Card pad className="stack" style={{ gap: 16 }} id="appearance" tabIndex={-1}>
              <CardTitle>Appearance</CardTitle>
              <div className="stack" style={{ gap: 8 }}>
                <span className="field__label" id="theme-label">
                  Theme
                </span>
                <Segmented
                  mode="radio"
                  ariaLabel="Theme"
                  options={[
                    { value: 'light', label: 'Light' },
                    { value: 'dark', label: 'Dark' },
                    { value: 'system', label: 'System' },
                  ]}
                  value={draft.theme ?? 'light'}
                  onChange={(v) => {
                    const theme = v as ThemePreference;
                    // Applies at once and is saved at once: no need to press Save for the theme.
                    applyTheme(theme);
                    set({ theme });
                    themeSave.mutate({ ...draft, theme });
                  }}
                />
                <span className="field__hint">System follows the light or dark setting of this device.</span>
              </div>
            </Card>
            <Card pad className="stack" style={{ gap: 16 }} id="start" tabIndex={-1}>
              <CardTitle>Start and scope</CardTitle>
              <Field label="Open the app on" hint="Leave on the default to follow what the administrator set for your role.">
                {(p) => <Select {...p} value={draft.landingPage ?? ''} placeholder="Default for my role" options={LANDING_OPTIONS} onChange={(e) => set({ landingPage: (e.target.value || null) as LandingPage | null })} />}
              </Field>
              <Field label="Default legal entity scope" hint="Applied when you open the app without a scope in the link.">
                {(p) => <Select {...p} value={draft.defaultEntityId ?? ''} placeholder="All entities" options={lookups.entities.filter((e) => e.isActive !== false).map((e) => ({ value: e.id, label: e.name }))} onChange={(e) => set({ defaultEntityId: e.target.value || null })} />}
              </Field>
              <label className="check">
                <input type="checkbox" checked={draft.autoWatch} onChange={(e) => set({ autoWatch: e.target.checked })} />
                Watch the contracts I create or am added to
              </label>
            </Card>
            <Card pad className="stack settings-grid__wide" style={{ gap: 16 }} id="digest" tabIndex={-1}>
              <CardTitle>Digest</CardTitle>
              <p className="secondary prose">A summary e-mail of your tasks, notice deadlines and changes on watched contracts.</p>
              <Segmented mode="radio" ariaLabel="Digest" options={[{ value: 'Off', label: 'Off' }, { value: 'Daily', label: 'Daily' }, { value: 'Weekly', label: 'Weekly' }]} value={draft.digest} onChange={(v) => set({ digest: v as DigestFrequency })} />
            </Card>
            <Card clip className="settings-grid__wide" id="notifications" tabIndex={-1} aria-labelledby="notif-title">
              <div className="card-band">
                <div className="card-band__text">
                  <h2 className="card-band__title" id="notif-title">
                    Notifications
                  </h2>
                  <p className="card-band__sub">Choose per event where you get the message. A channel an administrator has turned off cannot be turned on here.</p>
                </div>
                <span className="row-flex" style={{ gap: 6 }}>
                  <Button size="sm" variant="secondary" onClick={() => setEvents((ev) => setAll(ev, true))}>
                    Select all
                  </Button>
                  <Button size="sm" variant="secondary" onClick={() => setEvents((ev) => setAll(ev, false))}>
                    Clear all
                  </Button>
                </span>
              </div>
              <div className="table-wrap">
                <table className="table notif-grid">
                  <caption className="sr-only">Notification preferences: events by channel</caption>
                  <thead>
                    <tr>
                      <th scope="col">Event</th>
                      {PREF_CHANNELS.map((c) => (
                        <th scope="col" key={c.key} className="notif-grid__ch">
                          <span className="notif-grid__name">{c.label}</span>
                          <span className="notif-grid__bulk">
                            <button type="button" className="link-btn" aria-label={`Select all: ${channelName(c.key)}`} onClick={() => setEvents((ev) => setColumn(ev, c.key, true))}>
                              Select all
                            </button>
                            <button type="button" className="link-btn" aria-label={`Clear all: ${channelName(c.key)}`} onClick={() => setEvents((ev) => setColumn(ev, c.key, false))}>
                              Clear all
                            </button>
                          </span>
                        </th>
                      ))}
                    </tr>
                  </thead>
                  <tbody>
                    <tr className="notif-grid__master">
                      <th scope="row">All events</th>
                      {PREF_CHANNELS.map((c) => (
                        <td key={c.key} className="notif-grid__ch">
                          <ColumnCheck state={columnState(draft.events, c.key)} label={`All events: ${channelName(c.key)}`} onChange={(on) => setEvents((ev) => setColumn(ev, c.key, on))} />
                        </td>
                      ))}
                    </tr>
                    {draft.events.map((e) => (
                      <tr key={e.event}>
                        <th scope="row" style={{ fontWeight: 600 }}>
                          {e.label}
                        </th>
                        {PREF_CHANNELS.map((c) => {
                          const allowed = isAllowed(e, c.key);
                          return (
                            <td key={c.key} className="notif-grid__ch">
                              <input
                                type="checkbox"
                                className="check__box"
                                aria-label={`${e.label}: ${channelName(c.key)}`}
                                title={allowed ? undefined : 'Turned off by an administrator'}
                                disabled={!allowed}
                                checked={allowed && e[c.key]}
                                onChange={(x) => setEvents((ev) => setCell(ev, e.event, c.key, x.target.checked))}
                              />
                            </td>
                          );
                        })}
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            </Card>
            <div id="cover" tabIndex={-1} className="settings-grid__wide prefs__anchor">
              <MyCover />
            </div>
            {me.canManageTeamCover ? (
              <Card pad className="settings-grid__wide row-flex prefs__team" id="team" tabIndex={-1}>
                <span className="kv" style={{ flex: '1 1 260px' }}>
                  <span className="kv__v">Team cover</span>
                  <span className="kv__k">Set and review cover for the people in your department.</span>
                </span>
                <ButtonLink variant="secondary" size="md" to="/team-cover">
                  Open team cover
                </ButtonLink>
              </Card>
            ) : null}
          </div>
        </>
      )}
    </div>
  );
}
