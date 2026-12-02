// Vacation cover (release 5, owner item 2): people set cover for their own absence, department
// heads and entity managers for their people, administrators for everyone.
import { useMemo, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { ApiError } from '../api/api';
import { R5_PROBLEMS, type Cover, type CoverInput, type CoverScope, type Id, type TeamCoverPerson } from '../api/types';
import { qk, useApi, useLookups, useMe } from '../app/context';
import { Avatar, Button, Card, EmptyState, ErrorState, Field, Modal, Pill, SkeletonRows, TextInput, useToast } from '../components';
import { validateCover, type CoverPerson } from '../lib/cover';
import { formatDate, todayIso } from '../lib/dates';
import { fieldErrors } from '../lib/errors';
import { plural } from '../lib/format';
import { PersonPicker } from './Pickers';

const coverKey = (scope: CoverScope, past = false) => ['cover', scope, past] as const;
const TEAM_KEY = ['cover', 'team-people'] as const;

const STATE: Record<Cover['state'], { text: string; tone: 'green' | 'blue' | 'gray' }> = {
  Current: { text: 'Active now', tone: 'green' },
  Upcoming: { text: 'Upcoming', tone: 'blue' },
  Past: { text: 'Ended', tone: 'gray' },
};

function useCoverPeople(): CoverPerson[] {
  const lookups = useLookups();
  return useMemo(() => lookups.users.map((u) => ({ id: u.id, name: u.name, isActive: u.isActive, roles: u.roles, departmentIds: u.departmentIds, entityId: u.entityId ?? null })), [lookups.users]);
}

export interface CoverDialogProps {
  /** Edit this cover; null = new. */
  cover: Cover | null;
  /** The person who is away, when it is fixed (own cover, a row in the team view). */
  person?: { id: Id; name: string } | null;
  /** Who may be chosen as the person away when it is not fixed. */
  allowedUserIds?: Id[] | null;
  /** Covers already known for the person(s), to warn about an overlap before saving. */
  existing: Cover[];
  onClose: () => void;
}

/** Period + deputy. Validates as the API does and warns when the deputy cannot approve. */
export function CoverDialog({ cover, person, allowedUserIds, existing, onClose }: CoverDialogProps) {
  const api = useApi();
  const me = useMe();
  const client = useQueryClient();
  const toast = useToast();
  const people = useCoverPeople();
  const today = todayIso();
  const fixed = cover ? { id: cover.userId, name: cover.userName } : (person ?? null);
  const [draft, setDraft] = useState({ userId: fixed?.id ?? '', deputyId: cover?.deputyId ?? '', from: cover?.from ?? '', to: cover?.to ?? '', note: cover?.note ?? '' });
  const [tried, setTried] = useState(false);
  const [server, setServer] = useState<Record<string, string>>({});
  const check = validateCover(
    { userId: draft.userId || null, deputyId: draft.deputyId || null, from: draft.from, to: draft.to, note: draft.note },
    { users: people, existing, today, editingId: cover?.id, original: cover },
  );
  const errors: Record<string, string | undefined> = tried ? { ...check.errors, ...server } : server;
  const set = (patch: Partial<typeof draft>) => {
    setDraft((d) => ({ ...d, ...patch }));
    setServer({});
  };
  const own = draft.userId === me.id;
  const awayName = fixed?.name ?? people.find((p) => p.id === draft.userId)?.name ?? 'the person';

  const save = useMutation({
    mutationFn: (input: CoverInput) => (cover ? api.updateCover(cover.id, input) : api.createCover(input)),
    onSuccess: async (saved) => {
      await Promise.all([client.invalidateQueries({ queryKey: ['cover'] }), client.invalidateQueries({ queryKey: qk.approvals }), client.invalidateQueries({ queryKey: qk.admin('audit') })]);
      toast.show(cover ? 'Cover saved' : `${saved.deputyName} covers ${own ? 'for you' : `for ${saved.userName}`} from ${formatDate(saved.from)}`);
      onClose();
    },
    onError: (e) => {
      if (e instanceof ApiError && e.problem.type === R5_PROBLEMS.coverOverlap) setServer({ to: e.problem.detail ?? 'There is already cover in this period.' });
      else {
        const fe = fieldErrors(e);
        setServer(fe);
        if (Object.keys(fe).length === 0) toast.error(e);
      }
    },
  });
  const submit = () => {
    setTried(true);
    if (Object.keys(check.errors).length > 0) return;
    save.mutate({ userId: draft.userId, deputyId: draft.deputyId, from: draft.from, to: draft.to, note: draft.note.trim() || null });
  };

  return (
    <Modal
      title={cover ? 'Edit vacation cover' : own ? 'Set cover for my absence' : 'Set vacation cover'}
      subtitle="While the cover is active, approval steps for the person who is away go to the deputy."
      onClose={onClose}
      onSubmit={submit}
      footer={
        <>
          <Button variant="secondary" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" loading={save.isPending}>
            {cover ? 'Save cover' : 'Set cover'}
          </Button>
        </>
      }
    >
      <div className="form-grid form-grid--flat">
        {fixed ? (
          <div className="field">
            <div className="field__top">
              <span className="field__label">Who is away</span>
            </div>
            <span className="cover-fixed">{fixed.id === me.id ? `${fixed.name} (you)` : fixed.name}</span>
          </div>
        ) : (
          <Field label="Who is away" error={errors.userId}>
            {(p) => <PersonPicker {...p} value={draft.userId || null} clearLabel="Clear person" filter={allowedUserIds ? (u) => allowedUserIds.includes(u.id) : undefined} onChange={(id) => set({ userId: id ?? '' })} />}
          </Field>
        )}
        <Field label="Deputy" error={errors.deputyId} hint="The colleague who takes over approvals.">
          {(p) => <PersonPicker {...p} value={draft.deputyId || null} clearLabel="Clear deputy" filter={(u) => u.id !== draft.userId} onChange={(id) => set({ deputyId: id ?? '' })} />}
        </Field>
        <Field label="First day away" error={errors.from}>
          {(p) => <TextInput {...p} type="date" value={draft.from} onChange={(e) => set({ from: e.target.value })} />}
        </Field>
        <Field label="Last day away" error={errors.to}>
          {(p) => <TextInput {...p} type="date" value={draft.to} min={draft.from || today} onChange={(e) => set({ to: e.target.value })} />}
        </Field>
        <Field label="Note" optional error={errors.note} className="form-grid__full">
          {(p) => <TextInput {...p} value={draft.note} maxLength={200} placeholder="E.g. summer holiday, reachable by phone" onChange={(e) => set({ note: e.target.value })} />}
        </Field>
      </div>
      {check.warning ? (
        <div className="banner tone-amber" role="status">
          {check.warning.replace('the absent person', awayName)}
        </div>
      ) : null}
    </Modal>
  );
}

function CancelCover({ cover, onClose }: { cover: Cover; onClose: () => void }) {
  const api = useApi();
  const client = useQueryClient();
  const toast = useToast();
  const cancel = useMutation({
    mutationFn: () => api.deleteCover(cover.id),
    onSuccess: async () => {
      await Promise.all([client.invalidateQueries({ queryKey: ['cover'] }), client.invalidateQueries({ queryKey: qk.approvals })]);
      toast.show('Cover cancelled');
      onClose();
    },
    onError: (e) => {
      toast.error(e);
      onClose();
    },
  });
  return (
    <Modal
      title="Cancel this cover?"
      onClose={onClose}
      footer={
        <>
          <Button variant="secondary" onClick={onClose} data-autofocus="">
            Keep cover
          </Button>
          <Button variant="danger" loading={cancel.isPending} onClick={() => cancel.mutate()}>
            Cancel cover
          </Button>
        </>
      }
    >
      <p className="secondary">
        {cover.deputyName} will no longer cover for {cover.userName} ({formatDate(cover.from)} – {formatDate(cover.to)}). {cover.userName} gets their own approval steps again.
      </p>
    </Modal>
  );
}

/** One cover as a row: who, period, state, warning, actions. */
function CoverRow({ cover, meId, showPerson, first, onEdit, onCancel }: { cover: Cover; meId: Id; showPerson: boolean; first: boolean; onEdit: () => void; onCancel: () => void }) {
  const s = STATE[cover.state];
  const title = cover.deputyId === meId && cover.userId !== meId ? `You cover for ${cover.userName}` : showPerson ? `${cover.userName} is covered by ${cover.deputyName}` : `Covered by ${cover.deputyName}`;
  return (
    <li className="list-row list-row--wrap cover-row" style={first ? { borderTop: 0 } : undefined}>
      <span className="kv" style={{ flex: '1 1 240px' }}>
        <span className="kv__v">{title}</span>
        <span className="kv__k">
          {formatDate(cover.from)} – {formatDate(cover.to)}
          {cover.note ? ` · ${cover.note}` : ''}
        </span>
        {!cover.deputyCanApprove ? <span className="cover-row__warn">{cover.deputyIsActive ? `${cover.deputyName} cannot approve: approvals are not rerouted.` : `${cover.deputyName} is no longer active: approvals are not rerouted.`}</span> : null}
      </span>
      <Pill tone={s.tone}>{s.text}</Pill>
      {cover.canEdit ? (
        <span className="row-flex" style={{ gap: 4, flexWrap: 'nowrap' }}>
          <Button variant="ghost" size="sm" icon="edit" onClick={onEdit} aria-label={`Edit cover for ${cover.userName}, ${formatDate(cover.from)}`}>
            Edit
          </Button>
          <Button variant="ghost" size="sm" icon="x" onClick={onCancel} aria-label={`Cancel cover for ${cover.userName}, ${formatDate(cover.from)}`}>
            Cancel
          </Button>
        </span>
      ) : null}
    </li>
  );
}

/** My settings: my own current and upcoming cover, and the periods where I cover for others. */
export function MyCover() {
  const api = useApi();
  const me = useMe();
  const q = useQuery({ queryKey: coverKey('mine'), queryFn: () => api.getCover({ scope: 'mine' }) });
  const [editing, setEditing] = useState<Cover | 'new' | null>(null);
  const [cancelling, setCancelling] = useState<Cover | null>(null);
  const list = q.data ?? [];
  const mine = list.filter((c) => c.userId === me.id);
  return (
    <Card clip className="settings-grid__wide" aria-labelledby="my-cover-title">
      <div className="card-band">
        <div className="card-band__text">
          <h2 className="card-band__title" id="my-cover-title">
            Vacation cover
          </h2>
          <p className="card-band__sub">Choose a colleague who takes over your approvals while you are away.</p>
        </div>
        <Button size="sm" icon="plus" onClick={() => setEditing('new')}>
          Set cover
        </Button>
      </div>
      {q.isLoading ? (
        <SkeletonRows rows={2} label="Loading your cover" />
      ) : q.isError ? (
        <ErrorState text="Your cover could not be loaded." onRetry={() => void q.refetch()} />
      ) : list.length === 0 ? (
        <EmptyState compact icon="calendar" title="No cover planned" text="Set cover before you go on holiday, so approvals do not wait for you." />
      ) : (
        <ul aria-label="My vacation cover">
          {list.map((c, i) => (
            <CoverRow key={c.id} cover={c} meId={me.id} showPerson={false} first={i === 0} onEdit={() => setEditing(c)} onCancel={() => setCancelling(c)} />
          ))}
        </ul>
      )}
      {editing ? <CoverDialog cover={editing === 'new' ? null : editing} person={{ id: me.id, name: me.name }} existing={mine} onClose={() => setEditing(null)} /> : null}
      {cancelling ? <CancelCover cover={cancelling} onClose={() => setCancelling(null)} /> : null}
    </Card>
  );
}

/** The people a manager may set cover for, with their current and upcoming cover. */
export function TeamCover() {
  const api = useApi();
  const me = useMe();
  const q = useQuery({ queryKey: TEAM_KEY, queryFn: () => api.getTeamCover() });
  const [text, setText] = useState('');
  const [onlyCovered, setOnlyCovered] = useState(false);
  const [editing, setEditing] = useState<{ person: TeamCoverPerson; cover: Cover | null } | null>(null);
  const [cancelling, setCancelling] = useState<Cover | null>(null);
  const data = q.data;
  const needle = text.trim().toLowerCase();
  const people = (data?.people ?? []).filter((p) => (!needle || `${p.name} ${p.email} ${p.departmentNames.join(' ')}`.toLowerCase().includes(needle)) && (!onlyCovered || p.covers.length > 0));
  const scopeText = !data ? '' : data.all ? 'Everyone' : [...data.departments.map((d) => d.name), ...data.entities.map((e) => `${e.name} (entity)`)].join(', ');
  const away = (data?.people ?? []).filter((p) => p.covers.some((c) => c.state === 'Current')).length;

  if (q.isLoading) {
    return (
      <Card>
        <SkeletonRows rows={6} label="Loading the team" />
      </Card>
    );
  }
  if (q.isError || !data) {
    return (
      <Card>
        <ErrorState text="The team could not be loaded." onRetry={() => void q.refetch()} />
      </Card>
    );
  }
  return (
    <>
      <div className="toolbar">
        <label className="search-pill">
          <span className="sr-only">Search the team</span>
          <input type="search" placeholder="Search by name or department" value={text} onChange={(e) => setText(e.target.value)} />
        </label>
        <label className="check">
          <input type="checkbox" checked={onlyCovered} onChange={(e) => setOnlyCovered(e.target.checked)} />
          Only people with cover
        </label>
        <div className="spacer" />
        <span className="caption" aria-live="polite">
          {scopeText} · {plural(data.people.length, 'person', 'people')}
          {away ? ` · ${away} away now` : ''}
        </span>
      </div>
      <Card clip>
        {people.length === 0 ? (
          <EmptyState compact icon="users" title={data.people.length === 0 ? 'Nobody to set cover for' : 'No match'} text={data.people.length === 0 ? 'There are no active people in your departments yet.' : 'Change the search or show everyone.'} />
        ) : (
          <ul aria-label="Team cover" className="team-cover">
            {people.map((p) => (
              <li key={p.userId} className="team-cover__person">
                <div className="team-cover__head">
                  <Avatar initials={p.initials} size="sm" />
                  <span className="kv" style={{ flex: '1 1 200px', minWidth: 0 }}>
                    <span className="kv__v truncate">{p.name}</span>
                    <span className="kv__k truncate">
                      {[p.title, p.departmentNames.join(', ') || p.entityName].filter(Boolean).join(' · ')}
                      {p.isApprover ? ' · approver' : ''}
                    </span>
                  </span>
                  {p.covers.length === 0 ? <span className="caption team-cover__none">No cover planned</span> : null}
                  <Button variant="secondary" size="sm" icon="plus" onClick={() => setEditing({ person: p, cover: null })} aria-label={`Set cover for ${p.name}`}>
                    Set cover
                  </Button>
                </div>
                {p.covers.length > 0 ? (
                  <ul className="team-cover__covers" aria-label={`Cover for ${p.name}`}>
                    {p.covers.map((c, i) => (
                      <CoverRow key={c.id} cover={c} meId={me.id} showPerson={false} first={i === 0} onEdit={() => setEditing({ person: p, cover: c })} onCancel={() => setCancelling(c)} />
                    ))}
                  </ul>
                ) : null}
              </li>
            ))}
          </ul>
        )}
      </Card>
      {editing ? <CoverDialog cover={editing.cover} person={{ id: editing.person.userId, name: editing.person.name }} existing={editing.person.covers} onClose={() => setEditing(null)} /> : null}
      {cancelling ? <CancelCover cover={cancelling} onClose={() => setCancelling(null)} /> : null}
    </>
  );
}
