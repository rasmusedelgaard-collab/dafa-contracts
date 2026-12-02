import { Fragment, useEffect, useMemo, useState } from 'react';
import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useSearchParams } from 'react-router-dom';
import { qk, useApi } from '../../app/context';
import type { AuditEvent, AuditQuery, OutboxItem, OutboxQuery, OutboxStatus } from '../../api/types';
import { Button, Card, EmailFrame, EmptyState, ErrorState, Field, Icon, Modal, Pill, Segmented, Select, SkeletonRows, TextInput, useToast } from '../../components';
import { ChangesTable } from '../../features/Changes';
import { Combobox, PersonPicker, type PickOption } from '../../features/Pickers';
import { summarizeChanges } from '../../lib/audit';
import { formatDateTime } from '../../lib/dates';
import { plural, saveBlob, type Tone } from '../../lib/format';
import { outboxEventOptions, recipientOf } from '../../lib/outbox';
import { SectionHead } from './common';

/** "ApprovalDecision" -> "Approval decision" (older APIs without `actionLabel`). */
const actionLabel = (action: string) => action.replace(/[._]/g, ' ').replace(/([a-z])([A-Z])/g, '$1 $2').replace(/^(.)(.*)$/, (_m, a: string, rest: string) => a.toUpperCase() + rest.toLowerCase());

function useDebounced<T>(value: T, ms: number): T {
  const [v, setV] = useState(value);
  useEffect(() => {
    const t = window.setTimeout(() => setV(value), ms);
    return () => window.clearTimeout(t);
  }, [value, ms]);
  return v;
}

/** Type-ahead that picks one contract to filter by. */
function ContractPicker({ value, onChange }: { value: PickOption | null; onChange: (o: PickOption | null) => void }) {
  const api = useApi();
  const [text, setText] = useState('');
  const q = useDebounced(text.trim(), 250);
  const results = useQuery({ queryKey: qk.search(q), queryFn: () => api.search(q), enabled: q.length >= 2 });
  const options = useMemo(
    () => () => (results.data ?? []).filter((r) => r.kind === 'Contract').map((r) => ({ id: r.id, label: r.title, sub: r.subtitle })),
    [results.data],
  );
  return <Combobox ariaLabel="Contract" placeholder="Any contract" value={value} onChange={onChange} options={options} onQuery={setText} loading={results.isFetching} clearLabel="Clear the contract filter" />;
}

const AUDIT_KEYS = ['contractId', 'userId', 'action', 'field', 'from', 'to', 'q', 'changesOnly'] as const;

export function AuditLog() {
  const api = useApi();
  const toast = useToast();
  const [params, setParams] = useSearchParams();
  const get = (k: string) => params.get(k) ?? '';
  const page = Math.max(1, Number(params.get('page')) || 1);
  const [pickedTitle, setPickedTitle] = useState<string | null>(null);
  const [open, setOpen] = useState<Set<string>>(new Set());
  const [text, setText] = useState(get('q'));
  const debouncedText = useDebounced(text.trim(), 300);

  const set = (patch: Record<string, string | null>) => {
    const sp = new URLSearchParams(params);
    for (const [k, v] of Object.entries(patch)) {
      if (v) sp.set(k, v);
      else sp.delete(k);
    }
    if (!('page' in patch)) sp.delete('page');
    setParams(sp, { replace: true });
  };
  useEffect(() => {
    if (debouncedText !== get('q')) set({ q: debouncedText || null });
    // Only the typed text drives this.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [debouncedText]);

  const query: AuditQuery = {
    contractId: get('contractId') || undefined,
    userId: get('userId') || undefined,
    action: get('action') ? [get('action')] : undefined,
    field: get('field') || undefined,
    from: get('from') || undefined,
    to: get('to') || undefined,
    q: get('q') || undefined,
    changesOnly: get('changesOnly') === 'true' ? true : undefined,
    page,
  };
  const audit = useQuery({ queryKey: qk.admin('audit', query), queryFn: () => api.admin.getAudit(query), placeholderData: keepPreviousData });
  const facets = useQuery({ queryKey: qk.admin('audit-facets'), queryFn: () => api.admin.getAuditFacets(), staleTime: 60_000, retry: false });
  const data = audit.data;
  const pages = data ? Math.max(1, Math.ceil(data.total / data.pageSize)) : 1;
  const active = AUDIT_KEYS.filter((k) => get(k)).length;
  const contractTitle = pickedTitle ?? data?.items.find((i) => i.contractId === query.contractId)?.contractTitle ?? 'One contract';
  const allOpen = !!data && data.items.filter((e) => e.changes?.length).every((e) => open.has(e.id));

  const exportCsv = useMutation({
    mutationFn: () => api.admin.exportAudit(query),
    onSuccess: (f) => {
      saveBlob(f.blob, f.fileName);
      toast.show('The audit log is exported with from and to values');
    },
    onError: (e) => toast.error(e, 'The export could not be made. Try again.'),
  });
  const toggle = (id: string) =>
    setOpen((s) => {
      const next = new Set(s);
      if (next.has(id)) next.delete(id);
      else next.add(id);
      return next;
    });

  return (
    <>
      <SectionHead
        title="Audit log"
        text="Every create, change, decision, approval, access grant and file download, newest first, with the old and new value of each changed field. The log cannot be edited."
        action={
          <Button variant="secondary" icon="download" loading={exportCsv.isPending} onClick={() => exportCsv.mutate()}>
            Export CSV
          </Button>
        }
      />
      <Card pad className="filter-card" aria-label="Filters">
        <div className="filter-grid">
          <Field label="Search">{(p) => <TextInput {...p} type="search" placeholder="Text, field or value" value={text} onChange={(e) => setText(e.target.value)} />}</Field>
          <div className="field">
            <div className="field__top">
              <span className="field__label">Contract</span>
            </div>
            <ContractPicker
              value={query.contractId ? { id: query.contractId, label: contractTitle } : null}
              onChange={(o) => {
                setPickedTitle(o?.label ?? null);
                set({ contractId: o?.id ?? null });
              }}
            />
          </div>
          <div className="field">
            <div className="field__top">
              <span className="field__label">User</span>
            </div>
            <PersonPicker ariaLabel="User" placeholder="Anyone" includeInactive value={query.userId ?? null} onChange={(id) => set({ userId: id })} clearLabel="Clear the user filter" />
          </div>
          <Field label="Action">
            {(p) => <Select {...p} value={get('action')} placeholder="Any action" options={(facets.data?.actions ?? []).map((a) => ({ value: a.value, label: a.label }))} onChange={(e) => set({ action: e.target.value || null })} />}
          </Field>
          <Field label="Changed field">
            {(p) => <Select {...p} value={get('field')} placeholder="Any field" options={(facets.data?.fields ?? []).map((f) => ({ value: f.value, label: f.label }))} onChange={(e) => set({ field: e.target.value || null })} />}
          </Field>
          <Field label="From date">{(p) => <TextInput {...p} type="date" value={get('from')} max={get('to') || undefined} onChange={(e) => set({ from: e.target.value || null })} />}</Field>
          <Field label="To date">{(p) => <TextInput {...p} type="date" value={get('to')} min={get('from') || undefined} onChange={(e) => set({ to: e.target.value || null })} />}</Field>
        </div>
        <div className="filter-card__foot">
          <label className="check">
            <input type="checkbox" checked={get('changesOnly') === 'true'} onChange={(e) => set({ changesOnly: e.target.checked ? 'true' : null })} />
            Only events that changed a value
          </label>
          <div className="spacer" />
          {active > 0 ? (
            <Button
              variant="ghost"
              size="sm"
              icon="x"
              onClick={() => {
                setText('');
                setPickedTitle(null);
                setParams(new URLSearchParams(), { replace: true });
              }}
            >
              Clear {plural(active, 'filter')}
            </Button>
          ) : null}
        </div>
      </Card>
      <Card clip>
        {audit.isLoading ? (
          <SkeletonRows rows={8} label="Loading the audit log" />
        ) : audit.isError || !data ? (
          <ErrorState text="The audit log could not be loaded." onRetry={() => void audit.refetch()} />
        ) : data.items.length === 0 ? (
          <EmptyState compact title="No events" text={active ? 'Nothing matches these filters.' : 'Nothing has been logged yet.'} />
        ) : (
          <>
            <div className="table-wrap" style={{ opacity: audit.isPlaceholderData ? 0.6 : 1 }} aria-busy={audit.isPlaceholderData}>
              <table className="table audit-table">
                <caption className="sr-only">Audit log</caption>
                <thead>
                  <tr>
                    <th scope="col" className="audit-table__x">
                      <button
                        type="button"
                        className="audit-toggle"
                        aria-label={allOpen ? 'Collapse all rows' : 'Expand all rows'}
                        aria-expanded={allOpen}
                        onClick={() => setOpen(allOpen ? new Set() : new Set(data.items.filter((e) => e.changes?.length).map((e) => e.id)))}
                      >
                        <Icon name={allOpen ? 'chevronUp' : 'chevronDown'} size={14} stroke={2.4} />
                      </button>
                    </th>
                    <th scope="col">When</th>
                    <th scope="col" className="col-hide-sm">
                      Who
                    </th>
                    <th scope="col">What</th>
                    <th scope="col" className="col-hide-sm">
                      Contract or subject
                    </th>
                  </tr>
                </thead>
                <tbody>
                  {data.items.map((e) => (
                    <AuditRow key={e.id} event={e} open={open.has(e.id)} onToggle={() => toggle(e.id)} />
                  ))}
                </tbody>
              </table>
            </div>
            <div className="pager">
              <span aria-live="polite">
                {(data.page - 1) * data.pageSize + 1}–{Math.min(data.page * data.pageSize, data.total)} of {plural(data.total, 'event')}
              </span>
              <div className="spacer" />
              <Button variant="secondary" size="sm" icon="chevronLeft" disabled={page <= 1} onClick={() => set({ page: page > 2 ? String(page - 1) : null })}>
                Previous
              </Button>
              <Button variant="secondary" size="sm" disabled={page >= pages} onClick={() => set({ page: String(page + 1) })}>
                Next
              </Button>
            </div>
          </>
        )}
      </Card>
    </>
  );
}

function AuditRow({ event: e, open, onToggle }: { event: AuditEvent; open: boolean; onToggle: () => void }) {
  const changes = e.changes ?? [];
  const label = e.actionLabel ?? actionLabel(e.action);
  const target = e.contractId ? (
    <Link to={`/contracts/${e.contractId}`}>{e.contractTitle ?? 'Open contract'}</Link>
  ) : e.subject ? (
    <span>{e.subject}</span>
  ) : (
    <span className="secondary">–</span>
  );
  return (
    <Fragment>
      <tr className={open ? 'audit-table__row audit-table__row--open' : 'audit-table__row'}>
        <td className="audit-table__x">
          {changes.length > 0 ? (
            <button type="button" className="audit-toggle" aria-expanded={open} aria-controls={`audit-${e.id}`} aria-label={`${open ? 'Hide' : 'Show'} the ${plural(changes.length, 'change')}: ${e.text}`} onClick={onToggle}>
              <Icon name={open ? 'chevronUp' : 'chevronDown'} size={14} stroke={2.4} />
            </button>
          ) : null}
        </td>
        <td style={{ whiteSpace: 'nowrap' }}>{formatDateTime(e.at)}</td>
        <td className="col-hide-sm" style={{ whiteSpace: 'nowrap' }}>{e.who}</td>
        <td>
          <span className="kv">
            <span>{e.text}</span>
            <span className="kv__k">
              {label}
              {changes.length > 0 ? ` · ${plural(changes.length, 'field')} changed: ${summarizeChanges(changes)}` : ''}
              <span className="only-sm"> · {e.who}</span>
            </span>
            <span className="only-sm kv__k">{target}</span>
          </span>
        </td>
        <td className="col-hide-sm">{target}</td>
      </tr>
      {open && changes.length > 0 ? (
        <tr className="audit-table__detail" id={`audit-${e.id}`}>
          <td colSpan={5}>
            <ChangesTable changes={changes} caption={`Changes: ${e.text}`} />
          </td>
        </tr>
      ) : null}
    </Fragment>
  );
}

// ---------------------------------------------------------------------------
// Notification outbox
// ---------------------------------------------------------------------------

const STATUS_TONE: Record<OutboxStatus, Tone> = { Sent: 'green', Queued: 'blue', Failed: 'red', Stored: 'gray' };
const STATUS_TEXT: Record<OutboxStatus, string> = { Sent: 'Sent', Queued: 'Queued', Failed: 'Failed', Stored: 'Stored (test)' };

function MessageDialog({ id, onClose }: { id: string; onClose: () => void }) {
  const api = useApi();
  const client = useQueryClient();
  const toast = useToast();
  const [tab, setTab] = useState<'html' | 'text' | 'headers'>('html');
  const q = useQuery({ queryKey: qk.admin('outbox-message', id), queryFn: () => api.admin.getOutboxMessage(id) });
  const resend = useMutation({
    mutationFn: () => api.admin.resendOutboxMessage(id),
    onSuccess: async (m) => {
      await client.invalidateQueries({ queryKey: qk.admin('outbox-messages') });
      toast.show(`Sent again to ${recipientOf(m)}`);
      onClose();
    },
    onError: (e) => toast.error(e, 'The message could not be sent again.'),
  });
  const m = q.data;
  return (
    <Modal
      wide
      title={m?.subject ?? 'Message'}
      subtitle={m ? `To ${recipientOf(m)} · ${formatDateTime(m.createdAt)} · ${m.eventLabel}` : undefined}
      onClose={onClose}
      footer={
        <>
          {m?.contractId ? (
            <Link className="link-btn" to={`/contracts/${m.contractId}`} onClick={onClose}>
              Open contract {m.contractNo ?? ''}
            </Link>
          ) : null}
          <div className="spacer" />
          <Button variant="secondary" onClick={onClose}>
            Close
          </Button>
          <Button icon="send" loading={resend.isPending} disabled={!m} onClick={() => resend.mutate()}>
            Resend
          </Button>
        </>
      }
    >
      {q.isLoading ? (
        <SkeletonRows rows={6} label="Loading the message" />
      ) : q.isError || !m ? (
        <ErrorState text="The message could not be loaded." onRetry={() => void q.refetch()} />
      ) : (
        <>
          <div className="row-flex" style={{ gap: 10, justifyContent: 'space-between' }}>
            <Segmented
              mode="tabs"
              idBase="msg"
              ariaLabel="Message view"
              options={[
                { value: 'html', label: 'As received' },
                { value: 'text', label: 'Plain text' },
                { value: 'headers', label: 'Headers' },
              ]}
              value={tab}
              onChange={(v) => setTab(v as typeof tab)}
            />
            <Pill tone={STATUS_TONE[m.status]}>{STATUS_TEXT[m.status]}</Pill>
          </div>
          {m.status === 'Failed' && m.error ? (
            <div className="banner tone-red" role="alert">
              Not delivered: {m.error}
            </div>
          ) : null}
          <div role="tabpanel" id={`msg-panel-${tab}`} aria-labelledby={`msg-tab-${tab}`} className="msg-panel">
            {tab === 'html' ? (
              <EmailFrame tall html={m.html} title={`E-mail as received: ${m.subject}`} />
            ) : tab === 'text' ? (
              <pre className="mail-text mail-text--tall">{m.text}</pre>
            ) : (
              <dl className="kv-list msg-headers">
                <dt>From</dt>
                <dd>{m.headers.from}</dd>
                <dt>To</dt>
                <dd>{m.headers.to}</dd>
                {m.headers.replyTo ? (
                  <>
                    <dt>Reply to</dt>
                    <dd>{m.headers.replyTo}</dd>
                  </>
                ) : null}
                <dt>Subject</dt>
                <dd>{m.subject}</dd>
                <dt>Created</dt>
                <dd>{formatDateTime(m.createdAt)}</dd>
                <dt>Sent</dt>
                <dd>{m.headers.sentAt ? formatDateTime(m.headers.sentAt) : m.status === 'Stored' ? 'Not sent: the test site only stores messages' : 'Not sent yet'}</dd>
                <dt>Status</dt>
                <dd>
                  {STATUS_TEXT[m.headers.status]}
                  {m.attempts > 1 ? ` · ${m.attempts} attempts` : ''}
                </dd>
                {m.headers.error ? (
                  <>
                    <dt>Error</dt>
                    <dd>{m.headers.error}</dd>
                  </>
                ) : null}
                <dt>Event</dt>
                <dd>{m.eventLabel}</dd>
                <dt>Channel</dt>
                <dd>E-mail</dd>
                {m.headers.messageId ? (
                  <>
                    <dt>Message id</dt>
                    <dd className="msg-headers__mono">{m.headers.messageId}</dd>
                  </>
                ) : null}
                {m.resentFromId ? (
                  <>
                    <dt>Resent</dt>
                    <dd>A copy of an earlier message</dd>
                  </>
                ) : null}
              </dl>
            )}
          </div>
        </>
      )}
    </Modal>
  );
}

export function Outbox() {
  const api = useApi();
  const [params, setParams] = useSearchParams();
  const get = (k: string) => params.get(k) ?? '';
  const page = Math.max(1, Number(params.get('page')) || 1);
  const [text, setText] = useState(get('q'));
  const [recipient, setRecipient] = useState(get('recipient'));
  const q = useDebounced(text.trim(), 300);
  const r = useDebounced(recipient.trim(), 300);
  const set = (patch: Record<string, string | null>) => {
    const sp = new URLSearchParams(params);
    for (const [k, v] of Object.entries(patch)) {
      if (v) sp.set(k, v);
      else sp.delete(k);
    }
    if (!('page' in patch) && !('message' in patch)) sp.delete('page');
    setParams(sp, { replace: true });
  };
  useEffect(() => {
    if (q !== get('q') || r !== get('recipient')) set({ q: q || null, recipient: r || null });
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [q, r]);

  const query: OutboxQuery = { q: get('q') || undefined, recipient: get('recipient') || undefined, event: get('event') || undefined, status: (get('status') as OutboxStatus) || undefined, from: get('from') || undefined, to: get('to') || undefined, page };
  const outbox = useQuery({ queryKey: qk.admin('outbox-messages', query), queryFn: () => api.admin.getOutboxMessages(query), placeholderData: keepPreviousData });
  const settings = useQuery({ queryKey: qk.admin('notification-settings'), queryFn: () => api.admin.getNotificationSettings(), staleTime: 60_000, retry: false });
  const data = outbox.data;
  const pages = data ? Math.max(1, Math.ceil(data.total / data.pageSize)) : 1;
  const active = ['q', 'recipient', 'event', 'status', 'from', 'to'].filter((k) => get(k)).length;
  const openId = get('message');

  return (
    <>
      <SectionHead title="Notifications outbox" text="One row per e-mail the app has sent. Open a message to see it exactly as the recipient received it. On the test site nothing leaves the app: messages are only stored here." />
      <Card pad className="filter-card" aria-label="Filters">
        <div className="filter-grid">
          <Field label="Search">{(p) => <TextInput {...p} type="search" placeholder="Subject or recipient" value={text} onChange={(e) => setText(e.target.value)} />}</Field>
          <Field label="Recipient">{(p) => <TextInput {...p} type="search" placeholder="Name or e-mail" value={recipient} onChange={(e) => setRecipient(e.target.value)} />}</Field>
          <Field label="Event">
            {(p) => <Select {...p} value={get('event')} placeholder="Any event" options={outboxEventOptions(settings.data?.events ?? [])} onChange={(e) => set({ event: e.target.value || null })} />}
          </Field>
          <Field label="Status">
            {(p) => <Select {...p} value={get('status')} placeholder="Any status" options={(Object.keys(STATUS_TEXT) as OutboxStatus[]).map((s) => ({ value: s, label: STATUS_TEXT[s] }))} onChange={(e) => set({ status: e.target.value || null })} />}
          </Field>
          <Field label="From date">{(p) => <TextInput {...p} type="date" value={get('from')} max={get('to') || undefined} onChange={(e) => set({ from: e.target.value || null })} />}</Field>
          <Field label="To date">{(p) => <TextInput {...p} type="date" value={get('to')} min={get('from') || undefined} onChange={(e) => set({ to: e.target.value || null })} />}</Field>
        </div>
        {active > 0 ? (
          <div className="filter-card__foot">
            <div className="spacer" />
            <Button
              variant="ghost"
              size="sm"
              icon="x"
              onClick={() => {
                setText('');
                setRecipient('');
                setParams(new URLSearchParams(), { replace: true });
              }}
            >
              Clear {plural(active, 'filter')}
            </Button>
          </div>
        ) : null}
      </Card>
      <Card clip>
        {outbox.isLoading ? (
          <SkeletonRows rows={5} label="Loading the outbox" />
        ) : outbox.isError || !data ? (
          <ErrorState text="The outbox could not be loaded." onRetry={() => void outbox.refetch()} />
        ) : data.items.length === 0 ? (
          <EmptyState compact title={active ? 'No message matches' : 'No messages yet'} text={active ? 'Change or clear the filters.' : 'Reminders, escalations and approval messages show up here. Use "Run jobs now" to create the reminders that are due.'} />
        ) : (
          <>
            <div className="table-wrap" style={{ opacity: outbox.isPlaceholderData ? 0.6 : 1 }} aria-busy={outbox.isPlaceholderData}>
              <table className="table outbox-table">
                <caption className="sr-only">Sent messages</caption>
                <thead>
                  <tr>
                    <th scope="col">Date</th>
                    <th scope="col">Recipient</th>
                    <th scope="col">Subject</th>
                    <th scope="col" className="col-hide-sm">
                      Event
                    </th>
                    <th scope="col">Status</th>
                    <th scope="col" className="col-hide-sm">
                      Channel
                    </th>
                  </tr>
                </thead>
                <tbody>
                  {data.items.map((m) => (
                    <OutboxRow key={m.id} message={m} onOpen={() => set({ message: m.id })} />
                  ))}
                </tbody>
              </table>
            </div>
            <div className="pager">
              <span aria-live="polite">
                {(data.page - 1) * data.pageSize + 1}–{Math.min(data.page * data.pageSize, data.total)} of {plural(data.total, 'message')}
              </span>
              <div className="spacer" />
              <Button variant="secondary" size="sm" icon="chevronLeft" disabled={page <= 1} onClick={() => set({ page: page > 2 ? String(page - 1) : null })}>
                Previous
              </Button>
              <Button variant="secondary" size="sm" disabled={page >= pages} onClick={() => set({ page: String(page + 1) })}>
                Next
              </Button>
            </div>
          </>
        )}
      </Card>
      {openId ? <MessageDialog id={openId} onClose={() => set({ message: null })} /> : null}
    </>
  );
}

function OutboxRow({ message: m, onOpen }: { message: OutboxItem; onOpen: () => void }) {
  return (
    <tr className="table__row--click" onClick={onOpen}>
      <td style={{ whiteSpace: 'nowrap' }}>{formatDateTime(m.createdAt)}</td>
      <td>
        <span className="kv">
          <span className="kv__v">{recipientOf(m)}</span>
          {m.recipientName ? <span className="kv__k outbox-table__mail">{m.recipientEmail}</span> : null}
        </span>
      </td>
      <td>
        <button type="button" className="link-btn link-btn--text outbox-table__subject" onClick={(e) => { e.stopPropagation(); onOpen(); }} aria-label={`Open the message: ${m.subject}`}>
          {m.subject}
        </button>
        <span className="only-sm kv__k">{m.eventLabel}</span>
      </td>
      <td className="col-hide-sm">{m.eventLabel}</td>
      <td>
        <Pill tone={STATUS_TONE[m.status]} small>
          {STATUS_TEXT[m.status]}
        </Pill>
      </td>
      <td className="col-hide-sm">E-mail</td>
    </tr>
  );
}
