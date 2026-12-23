// Manage > Data control (December 2026): every document with the values the DAFA standard covers,
// compared with the rules as they are now. Administrators only; the API enforces the same.
import { useEffect, useState } from 'react';
import { keepPreviousData, useMutation, useQuery } from '@tanstack/react-query';
import { Link, useNavigate, useSearchParams } from 'react-router-dom';
import type { DataControlCheck, DataControlField, DataControlItem, DataControlQuery, Deviation } from '../api/types';
import { permissions, qk, useApi, useLookups, useMe } from '../app/context';
import { Button, ButtonLink, Card, ChipSelect, EmptyState, ErrorState, Icon, Pill, Segmented, SkeletonRows, StatusDot, Table, useToast, type Column } from '../components';
import { DeviationPill } from '../features/Standard';
import { parseFilter } from '../lib/drill';
import { ALL_STATUSES, plural, saveBlob, statusLabel } from '../lib/format';
import { usePhone } from '../lib/media';
import { CATEGORY_NAME, SIDE_OPTIONS, typeOptions, typesInCategories } from '../lib/sides';
import { NoAccess } from './NotFound';

const PAGE_SIZE = 25;
const CHECKS: { value: DataControlCheck; label: string }[] = [
  { value: 'all', label: 'All documents' },
  { value: 'outside', label: 'Outside standard' },
  { value: 'open', label: 'Not stated or unclear' },
  { value: 'within', label: 'Within standard' },
  { value: 'missing', label: 'Missing data' },
];
const NOTE_TONE: Record<Deviation['severity'], string> = { High: 'fg-red', Medium: 'fg-amber', Low: 'fg-blue', None: '' };
const detailId = (id: string) => `data-control-${id}`;
const flagsOf = (r: DataControlItem) => r.deviations.filter((d) => d.result !== 'Within');

/** One registered value, and under it what the standard asks for when they differ. */
function ValueCell({ item, field }: { item: DataControlItem; field: DataControlField }) {
  const value = item.values[field.key];
  const d = item.deviations.find((x) => x.field === field.key);
  const note = d?.result === 'Outside' ? `${d.severity}: ${d.standard}` : d?.result === 'Check' ? `Check: ${d.standard}` : null;
  return (
    <div className="dc-cell">
      {value ? (
        <span className="cell-clip" title={value}>
          {value}
        </span>
      ) : (
        <span className="caption">{value === '' ? 'Not stated' : 'Not applicable'}</span>
      )}
      {note && d ? (
        <span className={`cell-clip dc-cell__note ${d.result === 'Outside' ? NOTE_TONE[d.severity] : 'caption'}`} title={`Standard: ${d.standard}`}>
          {note}
        </span>
      ) : null}
    </div>
  );
}

/** Beneath an opened row: field by field, today's result beside the one kept at submission. */
function Detail({ item }: { item: DataControlItem }) {
  return (
    <section className="dc-detail" aria-label={`Comparison: ${item.title}`}>
      <div className="dc-detail__head">
        <span className="secondary">
          {item.contractNo} · {item.entityName} · {item.departmentName} · {item.ownerName}
        </span>
        <ButtonLink to={`/contracts/${item.id}`}>Open document</ButtonLink>
      </div>
      {item.missingData.length ? <p className="banner tone-amber">Missing data: {item.missingData.join(', ').toLowerCase()}</p> : null}
      {item.deviations.length === 0 ? (
        <p className="secondary">No DAFA standard is set for this kind of document.</p>
      ) : (
        <table className="dc-compare">
          <thead>
            <tr>
              <th scope="col">Registered value</th>
              <th scope="col">Standard today</th>
              <th scope="col">Result today</th>
              <th scope="col">Result at submission</th>
              <th scope="col">Reason given</th>
            </tr>
          </thead>
          <tbody>
            {item.deviations.map((d) => {
              const then = item.atSubmission?.find((x) => x.field === d.field);
              return (
                <tr key={d.field ?? d.text}>
                  <td>{d.text}</td>
                  <td>{d.standard}</td>
                  <td>
                    <DeviationPill item={d} />
                  </td>
                  <td>
                    {then ? (
                      <div className="dc-cell">
                        <span>
                          <DeviationPill item={then} />
                        </span>
                        {then.standard !== d.standard ? <span className="caption">Standard then: {then.standard}</span> : null}
                        {then.value !== d.value ? <span className="caption">Value then: {then.value || 'not stated'}</span> : null}
                        {then.laterChange ? <span className="caption">Entered after submission</span> : null}
                      </div>
                    ) : (
                      <span className="caption">{item.status === 'Draft' ? 'Not submitted yet' : 'Not compared'}</span>
                    )}
                  </td>
                  <td>{d.reason ?? <span className="caption">–</span>}</td>
                </tr>
              );
            })}
          </tbody>
        </table>
      )}
    </section>
  );
}

export function DataControl() {
  const me = useMe();
  if (!permissions(me).canControlData) {
    return <NoAccess title="You do not have access to Data control" text="Data control is for administrators." />;
  }
  return <DataControlPage />;
}

function DataControlPage() {
  const api = useApi();
  const lookups = useLookups();
  const toast = useToast();
  const navigate = useNavigate();
  const phone = usePhone();
  const [params, setParams] = useSearchParams();

  const check = CHECKS.find((c) => c.value === params.get('check'))?.value ?? 'all';
  const field = params.get('field') ?? '';
  const sort = params.get('sort') ?? 'standard';
  const q = params.get('q') ?? '';
  const page = Math.max(1, Number(params.get('page')) || 1);
  const openId = params.get('sel');
  const parsed = parseFilter(params);

  const update = (changes: Record<string, string | null>, keepPage = false) =>
    setParams(
      (prev) => {
        const next = new URLSearchParams(prev);
        if (!keepPage) {
          next.delete('page');
          next.delete('sel');
        }
        for (const [k, v] of Object.entries(changes)) {
          if (v) next.set(k, v);
          else next.delete(k);
        }
        return next;
      },
      { replace: true },
    );

  // The search box is local state, written to the URL after a short pause.
  const [text, setText] = useState(q);
  useEffect(() => setText(q), [q]);
  useEffect(() => {
    if (text === q) return;
    const t = window.setTimeout(() => update({ q: text.trim() ? text : null }), 250);
    return () => window.clearTimeout(t);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [text]);

  const filters: DataControlQuery = { ...parsed, q: q.trim() || undefined, check, field: field || undefined, sort };
  const query: DataControlQuery = { ...filters, page, pageSize: PAGE_SIZE };
  // Always asked again on opening the page: a changed rule changes the results.
  const list = useQuery({ queryKey: qk.dataControl(query), queryFn: () => api.admin.getDataControl(query), placeholderData: keepPreviousData, refetchOnMount: 'always' });
  const exportCsv = useMutation({
    mutationFn: () => api.admin.exportDataControl(filters),
    onSuccess: (file) => {
      saveBlob(file.blob, file.fileName);
      toast.show('Export downloaded');
    },
    onError: (e) => toast.error(e, 'The export could not be created. Try again.'),
  });

  const data = list.data;
  const items = data?.items ?? [];
  const total = data?.total ?? 0;
  const pages = Math.max(1, Math.ceil(total / PAGE_SIZE));
  // A page past the end (an old link, or a corrected document) goes to the last page.
  const pastEnd = !!data && !list.isPlaceholderData && page > pages;
  useEffect(() => {
    if (pastEnd) update({ page: pages <= 1 ? null : String(pages) }, true);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [pastEnd, pages]);

  const pick = (r: DataControlItem) => (phone ? navigate(`/contracts/${r.id}`) : update({ sel: openId === r.id ? null : r.id }, true));
  const hasFilters = check !== 'all' || !!field || Object.keys(parsed).length > 0;
  const refs = (xs: { id: string; name: string }[]) => xs.map((x) => ({ value: x.id, label: x.name }));
  const clip = (value: string) => (
    <span className="cell-clip" title={value}>
      {value}
    </span>
  );

  const title: Column<DataControlItem> = {
    key: 'title',
    header: 'Document',
    sortKey: 'title',
    minWidth: 230,
    grow: 2,
    render: (r) => (
      <div className="cell-title">
        <button type="button" className="cell-title__btn" title={r.title} aria-label={`${phone ? 'Open' : 'Compare'} ${r.title}`} aria-expanded={phone ? undefined : openId === r.id} aria-controls={openId === r.id ? detailId(r.id) : undefined} onClick={(e) => { e.stopPropagation(); pick(r); }}>
          {r.title}
        </button>
        <span className="caption cell-title__meta" title={`${r.counterparty} · ${r.typeName}`}>
          {r.counterparty} · {r.typeName}
        </span>
      </div>
    ),
  };
  const columns: Column<DataControlItem>[] = phone
    ? [
        title,
        {
          key: 'flags',
          header: 'Differences',
          render: (r) => {
            const flags = flagsOf(r);
            if (!flags.length) return <Pill tone={r.deviations.length ? 'green' : 'gray'}>{r.deviations.length ? 'Within standard' : 'No standard set'}</Pill>;
            return (
              <div className="dc-flags">
                {flags.map((d) => (
                  <Pill key={d.field} tone={d.result !== 'Outside' ? 'gray' : d.severity === 'High' ? 'red' : d.severity === 'Medium' ? 'amber' : 'blue'}>
                    {d.text}
                  </Pill>
                ))}
              </div>
            );
          },
        },
      ]
    : [
        title,
        {
          key: 'standard',
          header: 'Differences',
          sortKey: 'standard',
          minWidth: 130,
          render: (r) => {
            const outside = r.deviations.filter((d) => d.result === 'Outside');
            const open = r.deviations.filter((d) => d.result === 'NotStated' || d.result === 'Check').length;
            // The check sorts the most serious first.
            if (outside[0]) return <Pill tone={outside[0].severity === 'High' ? 'red' : outside[0].severity === 'Medium' ? 'amber' : 'blue'}>{outside.length} outside</Pill>;
            if (open) return <Pill tone="gray">{open} to check</Pill>;
            return r.deviations.length ? <Pill tone="green">Within</Pill> : <span className="caption">No standard set</span>;
          },
        },
        ...(data?.fields ?? []).map((f): Column<DataControlItem> => ({ key: f.key, header: f.label, minWidth: 170, grow: 1, render: (r) => <ValueCell item={r} field={f} /> })),
        { key: 'missing', header: 'Missing data', minWidth: 150, grow: 1, render: (r) => (r.missingData.length ? clip(r.missingData.join(', ')) : <span className="caption">–</span>) },
        { key: 'entity', header: 'Entity', sortKey: 'entity', minWidth: 150, grow: 1, render: (r) => clip(r.entityName) },
        { key: 'owner', header: 'Owner', sortKey: 'owner', minWidth: 140, grow: 1, render: (r) => clip(r.ownerName) },
        { key: 'status', header: 'Status', sortKey: 'status', minWidth: 120, render: (r) => <StatusDot status={r.status} /> },
      ];

  return (
    <div className="page rise" style={{ paddingTop: 10 }}>
      <div className="page-head">
        <div className="page-head__text">
          <h1 className="h1">Data control</h1>
          <span className="page-sub">
            Registered values compared with <Link to="/settings/dafa-standard">today&apos;s DAFA standard</Link>, drafts and ended documents included
          </span>
        </div>
        <div className="spacer hide-phone" />
        <Button variant="secondary" icon="download" loading={exportCsv.isPending} onClick={() => exportCsv.mutate()}>
          Export
        </Button>
      </div>

      <div className="toolbar toolbar--views">
        <Segmented ariaLabel="Result" options={CHECKS.map((c) => ({ value: c.value, label: data ? `${c.label} (${data.counts[c.value]})` : c.label }))} value={check} onChange={(v) => update({ check: v === 'all' ? null : v })} />
        <div className="spacer" />
        <label className="search-pill">
          <span className="sr-only">Search documents</span>
          <Icon name="search" size={15} stroke={2.2} />
          <input type="search" placeholder="Search" value={text} onChange={(e) => setText(e.target.value)} />
        </label>
      </div>
      <div className="toolbar toolbar--chips" role="group" aria-label="Filters">
        <ChipSelect label="Field" options={(data?.fields ?? []).filter((f) => f.hasRule || f.key === field).map((f) => ({ value: f.key, label: f.label }))} value={field} onChange={(v) => update({ field: v })} />
        <ChipSelect label="Entity" options={refs(lookups.entities)} value={parsed.entityId} onChange={(v) => update({ entity: v })} />
        <ChipSelect label="Department" options={refs(lookups.departments)} value={parsed.departmentId} onChange={(v) => update({ department: v })} />
        <ChipSelect label={CATEGORY_NAME} options={SIDE_OPTIONS} value={parsed.side} onChange={(v) => update({ side: v, type: null })} />
        <ChipSelect label="Type" options={typeOptions(typesInCategories(lookups.contractTypes, parsed.side))} value={parsed.typeId} onChange={(v) => update({ type: v })} />
        <ChipSelect label="Status" options={ALL_STATUSES.map((s) => ({ value: s, label: statusLabel(s) }))} value={parsed.status} onChange={(v) => update({ status: v })} />
      </div>

      <Card clip className="register-card">
        {list.isLoading ? (
          <SkeletonRows rows={8} label="Loading documents" />
        ) : list.isError ? (
          <ErrorState text="The documents could not be loaded." onRetry={() => void list.refetch()} />
        ) : items.length === 0 ? (
          <EmptyState
            icon="search"
            title={hasFilters ? 'No documents match these filters' : 'No documents yet'}
            text={hasFilters ? 'Choose another result, or clear the search and filters.' : 'Registered documents show up here.'}
            action={hasFilters ? <Button variant="secondary" size="md" onClick={() => setParams({}, { replace: true })}>Clear filters</Button> : undefined}
          />
        ) : (
          <>
            <div style={{ opacity: list.isPlaceholderData ? 0.6 : 1 }} aria-busy={list.isPlaceholderData}>
              <Table
                fixed
                fit={!phone}
                stickyColumns={phone ? 0 : 1}
                caption="Documents compared with the DAFA standard"
                columns={columns}
                rows={items}
                rowKey={(r) => r.id}
                sort={sort}
                onSort={(s) => update({ sort: s === 'standard' ? null : s })}
                onRowClick={pick}
                expandable={phone ? undefined : { key: openId, id: detailId, render: (r) => <Detail item={r} />, onClose: () => update({ sel: null }, true) }}
              />
            </div>
            <div className="pager">
              <span aria-live="polite">
                {(page - 1) * PAGE_SIZE + 1}–{Math.min(page * PAGE_SIZE, total)} of {plural(total, 'document')}
              </span>
              <div className="spacer" />
              <Button variant="secondary" size="sm" icon="chevronLeft" disabled={page <= 1} onClick={() => update({ page: page <= 2 ? null : String(page - 1), sel: null }, true)}>
                Previous
              </Button>
              <Button variant="secondary" size="sm" disabled={page >= pages} onClick={() => update({ page: String(page + 1), sel: null }, true)}>
                Next
              </Button>
            </div>
          </>
        )}
      </Card>
    </div>
  );
}
