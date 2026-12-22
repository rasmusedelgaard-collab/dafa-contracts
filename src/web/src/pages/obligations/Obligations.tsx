import { useEffect, useMemo, useState } from 'react';
import { keepPreviousData, useMutation, useQuery } from '@tanstack/react-query';
import { Link, useSearchParams } from 'react-router-dom';
import { apiMode } from '../../api';
import { useApi, useScope } from '../../app/context';
import type { ObligationListItem, ObligationQuery, ObligationScope, ObligationStatusFilter } from '../../api/types';
import { Button, Card, EmptyState, ErrorState, Icon, Pill, Segmented, SkeletonRows, Table, useToast, type Column } from '../../components';
import { CompleteObligationDialog, ObligationHistoryDialog, ReassignObligationsDialog } from '../../features/ObligationDialogs';
import { csvBlob } from '../../lib/csv';
import { daysBetween, formatDate, formatDateTime, todayIso } from '../../lib/dates';
import { plural, saveBlob } from '../../lib/format';
import { usePhone } from '../../lib/media';

const PAGE_SIZE = 50;

const SCOPES: { value: ObligationScope; label: string }[] = [
  { value: 'mine', label: 'Mine' },
  { value: 'department', label: 'My department' },
  { value: 'all', label: 'All I can see' },
];

const STATUSES: ObligationStatusFilter[] = ['open', 'overdue', 'due30', 'nodue', 'done', 'all'];
const STATUS_LABEL: Record<ObligationStatusFilter, string> = {
  open: 'Open',
  overdue: 'Overdue',
  due30: 'Due in 30 days',
  nodue: 'No due date',
  done: 'Done',
  all: 'All',
};

const isScope = (v: string | null): v is ObligationScope => !!v && SCOPES.some((s) => s.value === v);
const isStatus = (v: string | null): v is ObligationStatusFilter => !!v && (STATUSES as string[]).includes(v);

const repeatText = (months: number | null) => (!months ? 'One-off' : months === 1 ? 'Every month' : months === 12 ? 'Every year' : `Every ${months} months`);

function DuePill({ row, today }: { row: ObligationListItem; today: string }) {
  if (row.status === 'Done') return <Pill tone="green">Done</Pill>;
  if (!row.dueDate) return <Pill tone="gray">No due date</Pill>;
  const days = daysBetween(today, row.dueDate);
  if (days < 0) return <Pill tone="red">Overdue by {plural(-days, 'day')}</Pill>;
  if (days === 0) return <Pill tone="red">Due today</Pill>;
  if (days <= 30) return <Pill tone="amber">Due in {plural(days, 'day')}</Pill>;
  return <Pill tone="gray">Open</Pill>;
}

type Dialog = { kind: 'complete'; ids: string[]; title: string } | { kind: 'history'; id: string; title: string } | { kind: 'reassign'; ids: string[] } | null;

/**
 * December 2026: every task and obligation across the documents the user can see, with quick
 * views, search, bulk "mark done" and (administrators and document owners) bulk reassign.
 * Rasmus decided: one kind of item (no task/obligation split), internal only, default "Mine, open".
 */
export function Obligations() {
  const api = useApi();
  const scope = useScope();
  const toast = useToast();
  const phone = usePhone();
  const [params, setParams] = useSearchParams();
  const who: ObligationScope = isScope(params.get('scope')) ? (params.get('scope') as ObligationScope) : 'mine';
  const status: ObligationStatusFilter = isStatus(params.get('status')) ? (params.get('status') as ObligationStatusFilter) : 'open';
  const page = Math.max(1, Number(params.get('page')) || 1);
  const [text, setText] = useState(params.get('q') ?? '');
  const [selected, setSelected] = useState<string[]>([]);
  const [dialog, setDialog] = useState<Dialog>(null);
  const today = todayIso();

  const update = (next: Record<string, string | null>) => {
    const p = new URLSearchParams(params);
    for (const [k, v] of Object.entries(next)) {
      if (v === null || v === '') p.delete(k);
      else p.set(k, v);
    }
    if (!('page' in next)) p.delete('page');
    setParams(p, { replace: true });
    setSelected([]);
  };

  // Search waits for a short pause in typing.
  useEffect(() => {
    const t = setTimeout(() => {
      if ((params.get('q') ?? '') !== text.trim()) update({ q: text.trim() || null });
    }, 250);
    return () => clearTimeout(t);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [text]);

  const query: ObligationQuery = { scope: who, status, q: params.get('q') ?? undefined, page, pageSize: PAGE_SIZE };
  const list = useQuery({
    queryKey: ['contracts', 'obligations', query, scope.entityIds],
    queryFn: () => api.getObligationList(query, scope.entityIds),
    placeholderData: keepPreviousData,
  });
  const items = useMemo(() => list.data?.items ?? [], [list.data]);
  const counts = list.data?.counts;
  const total = list.data?.total ?? 0;
  const pages = Math.max(1, Math.ceil(total / PAGE_SIZE));

  const exportAll = useMutation({
    mutationFn: () => api.getObligationList({ ...query, page: 1, pageSize: 500 }, scope.entityIds),
    onSuccess: (r) => {
      const header = ['Task or obligation', 'Document', 'Counterparty', 'Legal entity', 'Department', 'Responsible', 'Due date', 'Repeats', 'Status', 'Last done', 'Last done by', 'Last note'];
      const rows = r.items.map((i) => [i.description, i.contractTitle, i.counterpartyName, i.entityName, i.departmentName, i.responsibleName, i.dueDate ?? '', repeatText(i.frequencyMonths), i.status === 'Done' ? 'Done' : i.overdue ? 'Overdue' : 'Open', i.lastCompletedAt ? i.lastCompletedAt.slice(0, 10) : '', i.lastCompletedByName ?? '', i.lastNote ?? '']);
      saveBlob(csvBlob(header, rows), `tasks-and-obligations-${today}.csv`);
      toast.show(`${plural(r.items.length, 'row')} exported${r.total > r.items.length ? ` (first ${r.items.length} of ${r.total})` : ''}`);
    },
    onError: (e) => toast.error(e),
  });

  const pageIds = items.map((i) => i.id);
  const allOnPage = pageIds.length > 0 && pageIds.every((id) => selected.includes(id));
  const selectedRows = items.filter((i) => selected.includes(i.id));
  const canCompleteSelected = selectedRows.length > 0 && selectedRows.every((r) => r.canManage && r.status === 'Open');
  const canReassignSelected = selectedRows.length > 0 && selectedRows.every((r) => r.canReassign);

  const columns: Column<ObligationListItem>[] = [
    {
      key: 'select',
      header: <input type="checkbox" className="check__box" aria-label="Select all on this page" checked={allOnPage} onChange={(e) => setSelected(e.target.checked ? [...new Set([...selected, ...pageIds])] : selected.filter((id) => !pageIds.includes(id)))} />,
      render: (r) => <input type="checkbox" className="check__box" aria-label={`Select ${r.description}`} checked={selected.includes(r.id)} onChange={(e) => setSelected(e.target.checked ? [...selected, r.id] : selected.filter((x) => x !== r.id))} />,
      minWidth: 44,
    },
    {
      key: 'description',
      header: 'Task or obligation',
      minWidth: 200,
      grow: 3,
      render: (r) => (
        <div className="stack" style={{ gap: 2 }}>
          <span style={{ fontWeight: 600, color: r.status === 'Done' ? 'var(--text-2)' : undefined }}>{r.description}</span>
          {r.lastNote ? <span className="caption" title={r.lastNote}>Last note: {r.lastNote}</span> : null}
        </div>
      ),
    },
    {
      key: 'document',
      header: 'Document',
      minWidth: 170,
      grow: 2,
      render: (r) => (
        <div className="stack" style={{ gap: 2 }}>
          <Link to={`/contracts/${r.contractId}`}>{r.contractTitle}</Link>
          <span className="caption">{r.counterpartyName}</span>
        </div>
      ),
    },
    { key: 'responsible', header: 'Responsible', minWidth: 120, grow: 1, render: (r) => r.responsibleName },
    {
      key: 'due',
      header: 'Due date',
      minWidth: 110,
      render: (r) => (
        <div className="stack" style={{ gap: 2 }}>
          <span>{formatDate(r.dueDate)}</span>
          <span className="caption">{repeatText(r.frequencyMonths)}</span>
        </div>
      ),
    },
    {
      key: 'status',
      header: 'Status',
      minWidth: 150,
      render: (r) => (
        <div className="stack" style={{ gap: 4, alignItems: 'flex-start' }}>
          <DuePill row={r} today={today} />
          {r.lastCompletedAt ? (
            <span className="caption cell-clip" title={`Last done ${formatDateTime(r.lastCompletedAt)}${r.lastCompletedByName ? ` by ${r.lastCompletedByName}` : ''}`}>
              Last done {formatDate(r.lastCompletedAt.slice(0, 10))}
              {r.lastCompletedByName ? `, ${r.lastCompletedByName}` : ''}
            </span>
          ) : null}
        </div>
      ),
    },
    {
      key: 'actions',
      header: <span className="sr-only">Actions</span>,
      // Room for "Mark done" and the history button plus the cell padding; never clipped.
      minWidth: 180,
      render: (r) => (
        <div className="row-flex" style={{ gap: 6, justifyContent: 'safe flex-end', flexWrap: 'nowrap' }}>
          {r.canManage && r.status === 'Open' ? (
            <Button size="sm" icon="check" aria-label={`Mark done: ${r.description}`} onClick={() => setDialog({ kind: 'complete', ids: [r.id], title: r.description })}>
              Mark done
            </Button>
          ) : null}
          <Button variant="secondary" size="sm" iconOnly icon="clock" title="History" aria-label={`History: ${r.description}`} onClick={() => setDialog({ kind: 'history', id: r.id, title: r.description })} />
        </div>
      ),
    },
  ];

  const statusOptions = STATUSES.map((s) => {
    const n = !counts ? null : s === 'open' ? counts.open : s === 'overdue' ? counts.overdue : s === 'due30' ? counts.due30 : s === 'nodue' ? counts.noDueDate : s === 'done' ? counts.done : null;
    return { value: s, label: n === null ? STATUS_LABEL[s] : `${STATUS_LABEL[s]} ${n}` };
  });
  const filtered = who !== 'mine' || status !== 'open' || !!params.get('q');

  return (
    <div className="page rise" style={{ paddingTop: 10 }}>
      <div className="page-head">
        <div className="page-head__text">
          <h1 className="h1">Tasks and obligations</h1>
          <span className="page-sub">What has to be done during the documents' lifetime, across every document you can see</span>
        </div>
        <div className="spacer" />
        {counts && counts.overdue > 0 ? <span className="count-pill tone-red">{counts.overdue} overdue</span> : null}
        {counts && counts.due30 > 0 ? <span className="count-pill tone-amber">{counts.due30} due in 30 days</span> : null}
      </div>

      <div className="toolbar toolbar--views">
        <Segmented ariaLabel="Whose tasks and obligations" options={SCOPES} value={who} onChange={(v) => update({ scope: v === 'mine' ? null : v })} />
        <div className="spacer" />
        {phone ? null : (
          <Button variant="secondary" size="sm" icon="download" loading={exportAll.isPending} onClick={() => exportAll.mutate()}>
            Export
          </Button>
        )}
        <label className="search-pill">
          <span className="sr-only">Search tasks and obligations</span>
          <Icon name="search" size={15} stroke={2.2} />
          <input type="search" placeholder="Search" value={text} onChange={(e) => setText(e.target.value)} />
        </label>
      </div>
      <div className="toolbar toolbar--chips">
        <Segmented size="sm" ariaLabel="Status" options={statusOptions} value={status} onChange={(v) => update({ status: v === 'open' ? null : v })} />
      </div>

      {selected.length > 0 ? (
        <div className="bulkbar" role="region" aria-label="Selected tasks and obligations">
          <strong>{plural(selected.length, 'item')} selected</strong>
          <div className="bulkbar__actions">
            <Button
              variant="on-dark"
              size="sm"
              icon="check"
              disabled={!canCompleteSelected}
              title={canCompleteSelected ? undefined : 'Some selected items are done already, or you cannot complete them'}
              onClick={() => setDialog({ kind: 'complete', ids: selected, title: plural(selected.length, 'task or obligation', 'tasks and obligations') })}
            >
              Mark done
            </Button>
            <Button
              variant="on-dark-ghost"
              size="sm"
              icon="users"
              disabled={!canReassignSelected}
              title={canReassignSelected ? undefined : 'Only an administrator or the document owner can change the responsible person'}
              onClick={() => setDialog({ kind: 'reassign', ids: selected })}
            >
              Change responsible
            </Button>
          </div>
          <div className="spacer" />
          <Button variant="on-dark-ghost" size="sm" icon="x" onClick={() => setSelected([])}>
            Clear
          </Button>
        </div>
      ) : null}

      <Card clip className="register-card">
        {list.isLoading ? (
          <SkeletonRows rows={8} label="Loading tasks and obligations" />
        ) : list.isError ? (
          <ErrorState text="The tasks and obligations could not be loaded." onRetry={() => void list.refetch()} />
        ) : items.length === 0 ? (
          <EmptyState
            icon="check"
            title={filtered ? 'Nothing matches these filters' : 'You are all caught up'}
            text={filtered ? 'Try another view, or clear the search.' : 'Tasks and obligations you are responsible for show up here. Add them on a document, under "Tasks and obligations".'}
            action={filtered ? <Button variant="secondary" size="md" onClick={() => { setText(''); update({ scope: null, status: null, q: null }); }}>Clear filters</Button> : undefined}
          />
        ) : (
          <>
            <div style={{ opacity: list.isPlaceholderData ? 0.6 : 1 }} aria-busy={list.isPlaceholderData}>
              <Table fixed fit={!phone} stickyColumns={phone ? 0 : 2} caption="Tasks and obligations" columns={columns} rows={items} rowKey={(r) => r.id} />
            </div>
            <div className="pager">
              <span aria-live="polite">
                {(page - 1) * PAGE_SIZE + 1}–{Math.min(page * PAGE_SIZE, total)} of {total}
              </span>
              <div className="spacer" />
              <Button variant="secondary" size="sm" icon="chevronLeft" disabled={page <= 1} onClick={() => update({ page: page - 1 <= 1 ? null : String(page - 1) })}>
                Previous
              </Button>
              <Button variant="secondary" size="sm" disabled={page >= pages} onClick={() => update({ page: String(page + 1) })}>
                Next
              </Button>
            </div>
          </>
        )}
      </Card>
      {apiMode === 'mock' ? <p className="caption">Sample data.</p> : null}

      {dialog?.kind === 'complete' ? <CompleteObligationDialog ids={dialog.ids} title={dialog.title} onClose={() => setDialog(null)} onDone={() => setSelected([])} /> : null}
      {dialog?.kind === 'history' ? <ObligationHistoryDialog id={dialog.id} title={dialog.title} onClose={() => setDialog(null)} /> : null}
      {dialog?.kind === 'reassign' ? <ReassignObligationsDialog ids={dialog.ids} onClose={() => setDialog(null)} onDone={() => setSelected([])} /> : null}
    </div>
  );
}
