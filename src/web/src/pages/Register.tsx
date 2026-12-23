import { useEffect, useState, type ReactNode } from 'react';
import { createPortal } from 'react-dom';
import { keepPreviousData, useMutation, useQuery } from '@tanstack/react-query';
import { useNavigate, useSearchParams } from 'react-router-dom';
import { apiMode } from '../api';
import { qk, useApi, useAppConfig, useLookups, useScope } from '../app/context';
import type { ContractFilter, ContractListItem, ContractQuery, ContractSort, ContractView, RegisterColumn } from '../api/types';
import { Button, ButtonLink, Card, ChipSelect, EmptyState, ErrorState, Icon, Segmented, Skeleton, SkeletonRows, Table, useToast, type Column } from '../components';
import { BulkBar } from '../features/Bulk';
import { contractColumns, defaultColumns, TagList, useColumnBudget } from '../features/columns';
import { ColumnChooser, ViewsMenu } from '../features/Views';
import { applyDrill, chipsOf, filterToParams as filterParams, parseFilter } from '../lib/drill';
import { filterSpecFor, HeaderFilter } from '../features/HeaderFilters';
import { sanitizeColumns } from '../lib/views';
import { formatDate, noticeTone } from '../lib/dates';
import { ALL_STATUSES, formatMoneyCompact, plural, saveBlob, statusLabel } from '../lib/format';
import { useNarrow, usePhone } from '../lib/media';
import { CATEGORY_NAME, SIDE_OPTIONS, keepTypesInCategories, typesInCategories, typeOptions } from '../lib/sides';

const VIEWS: { value: ContractView; label: string }[] = [
  { value: 'all', label: 'All documents' },
  { value: 'due90', label: 'Notice in 90 days' },
  { value: 'approval', label: 'In approval' },
  { value: 'mine', label: 'Mine' },
  { value: 'missing', label: 'Missing data' },
  { value: 'myDrafts', label: 'My drafts' },
];
const PAGE_SIZE = 15;
/** Phone layout: the table headers (and their sort buttons) are hidden, so sorting is a select. */
const SORTS: { value: ContractSort; label: string }[] = [
  { value: 'notice', label: 'Notice deadline' },
  { value: 'title', label: 'Title' },
  { value: '-value', label: 'Highest value' },
  { value: 'status', label: 'Status' },
  { value: 'entity', label: 'Legal entity' },
];

const isView = (v: string | null): v is ContractView => VIEWS.some((x) => x.value === v);

/** The id of a contract's detail row (the quick look beneath its row). */
const peekId = (id: string) => `contract-peek-${id}`;

/** Quick look: opens beneath the clicked row, laid out across the visible width of the table. */
function QuickLook({ item }: { item: ContractListItem }) {
  const api = useApi();
  const detail = useQuery({ queryKey: qk.contractPeek(item.id), queryFn: () => api.getContract(item.id, { peek: true }) });
  const d = detail.data;
  const tone = noticeTone(item.daysToNotice);
  const pending = <Skeleton width={90} height={16} />;
  return (
    <section className="peek" aria-label={`Quick look: ${item.title}`}>
      <div className="peek__head">
        <span className="eyebrow peek__eyebrow">Quick look</span>
        <h2 className="peek__title">{item.title}</h2>
        <span className="secondary peek__sub">
          {item.counterparty} · {item.entityName}
        </span>
      </div>
      <div className="peek__days">
        <span className={`peek__n fg-${tone}`}>{item.daysToNotice === null ? '–' : Math.abs(item.daysToNotice)}</span>
        {item.daysToNotice === null ? (
          <span>{item.missingData.includes('Notice period') ? 'No notice deadline: the notice period is missing' : ['NoticeGiven', 'Expired', 'Terminated'].includes(item.status) ? `No notice deadline: ${statusLabel(item.status).toLowerCase()}` : 'No notice deadline'}</span>
        ) : (
          <span>
            {item.daysToNotice < 0 ? 'days past the notice deadline' : 'days to notice deadline'}
            <br />
            {formatDate(item.noticeDeadline)}
          </span>
        )}
      </div>
      <dl className="peek__facts">
        <div className="kv">
          <dt className="kv__k">Annual value</dt>
          <dd className="kv__v">{formatMoneyCompact(item.annualValue, item.currency)}</dd>
        </div>
        <div className="kv">
          <dt className="kv__k">Renewal</dt>
          <dd className="kv__v">{d ? (d.autoRenew && d.renewalMonths ? `Auto, ${d.renewalMonths} months` : d.endDate ? 'Fixed term' : 'Open-ended') : pending}</dd>
        </div>
        <div className="kv">
          <dt className="kv__k">Department</dt>
          <dd className="kv__v">{item.departmentName}</dd>
        </div>
        <div className="kv">
          <dt className="kv__k">Documents</dt>
          <dd className="kv__v">{d ? plural(d.documents.length, 'file') : pending}</dd>
        </div>
        <div className="kv">
          <dt className="kv__k">Owner</dt>
          <dd className="kv__v">{item.ownerName}</dd>
        </div>
        <div className="kv">
          <dt className="kv__k">Document no.</dt>
          <dd className="kv__v">{item.contractNo}</dd>
        </div>
      </dl>
      <div className="peek__actions">
        {item.tags?.length ? <TagList tags={item.tags} max={6} /> : null}
        {item.missingData.length > 0 ? <p className="banner tone-amber">Missing: {item.missingData.join(', ').toLowerCase()}</p> : null}
        <ButtonLink to={`/contracts/${item.id}`}>Open document</ButtonLink>
      </div>
    </section>
  );
}

/** Renders its children in the top bar, next to "New contract" (Register.dc.html has Export there). */
function TopBarActions({ children }: { children: ReactNode }) {
  const [target, setTarget] = useState<HTMLElement | null>(null);
  useEffect(() => setTarget(document.getElementById('topbar-actions')), []);
  return target ? createPortal(children, target) : null;
}

export function Register() {
  const api = useApi();
  const lookups = useLookups();
  const scope = useScope();
  const toast = useToast();
  const navigate = useNavigate();
  const [params, setParams] = useSearchParams();
  const phone = usePhone();
  const narrow = useNarrow();
  const config = useAppConfig();
  const budget = useColumnBudget();
  const [choosing, setChoosing] = useState(false);
  const [selected, setSelected] = useState<string[]>([]);

  const view: ContractView = isView(params.get('view')) ? (params.get('view') as ContractView) : 'all';
  const q = params.get('q') ?? '';
  const sort = (params.get('sort') ?? 'notice') as ContractSort;
  const page = Math.max(1, Number(params.get('page')) || 1);
  const selectedId = params.get('sel');

  /** Updates URL params; any filter change goes back to page 1. */
  const update = (changes: Record<string, string | null>, keepPage = false) => {
    setParams(
      (prev) => {
        const next = new URLSearchParams(prev);
        if (!keepPage) next.delete('page');
        for (const [k, v] of Object.entries(changes)) {
          if (v === null || v === '') next.delete(k);
          else next.set(k, v);
        }
        return next;
      },
      { replace: true },
    );
  };

  /** A contract category narrows the types: chosen types outside it are dropped. */
  const changeCategory = (side: string) => {
    const chosen = ([] as string[]).concat(parsed.typeId ?? []);
    const keep = keepTypesInCategories(lookups.contractTypes, chosen, side);
    setParams(
      (prev) => {
        const next = new URLSearchParams(prev);
        next.delete('page');
        next.delete('sel');
        if (side) next.set('side', side);
        else next.delete('side');
        if (keep.length !== chosen.length) {
          next.delete('type');
          for (const id of keep) next.append('type', id);
        }
        return next;
      },
      { replace: true },
    );
  };

  // The search box is local state, written to the URL after a short pause.
  const [text, setText] = useState(q);
  useEffect(() => setText(q), [q]);
  useEffect(() => {
    if (text === q) return;
    const t = window.setTimeout(() => update({ q: text.trim() ? text : null }), 250);
    return () => window.clearTimeout(t);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [text]);

  // Release 3: every filter of the shared contract filter comes from the URL (saved views, Overview
  // links), repeated parameters included. The URL is the only state: the entity scope in the top
  // bar is the same `entity` parameter.
  const parsed = parseFilter(params);
  const filters: ContractQuery = {
    ...parsed,
    view,
    q: q.trim() || undefined,
    sort,
  };
  const query: ContractQuery = { ...filters, page, pageSize: PAGE_SIZE };

  const list = useQuery({ queryKey: qk.contractList(query), queryFn: () => api.getContracts(query), placeholderData: keepPreviousData });
  // Everything the user can see, to say how many contracts in how many legal entities (up to 200 rows).
  const all = useQuery({ queryKey: qk.contractList({ count: true }), queryFn: () => api.getContracts({ pageSize: 200 }) });
  const entityCount = all.data && all.data.total <= all.data.items.length ? new Set(all.data.items.map((i) => i.entityName)).size : null;

  const exportCsv = useMutation({
    mutationFn: () => api.exportContracts(filters),
    onSuccess: (file) => {
      saveBlob(file.blob, file.fileName);
      toast.show('Export downloaded');
    },
    onError: (e) => toast.error(e, 'The export could not be created. Try again.'),
  });

  const items = list.data?.items ?? [];
  const total = list.data?.total ?? 0;
  const pages = Math.max(1, Math.ceil(total / PAGE_SIZE));
  // A page past the end (an old link, or a filter that shortened the list) goes to the last page.
  const pastEnd = !!list.data && !list.isPlaceholderData && page > pages;
  useEffect(() => {
    if (pastEnd) update({ page: pages <= 1 ? null : String(pages) }, true);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [pastEnd, pages]);
  // The row whose quick look is open beneath it (`sel` in the URL). None by default; a phone has none.
  const peek = phone ? null : (items.find((i) => i.id === selectedId) ?? null);
  // Filters without a select of their own in the toolbar get a breadcrumb; its "without" is the whole filter minus that chip.
  const extraChips = chipsOf(parsed, lookups, { tags: Object.fromEntries(config.tags.map((t) => [t.id, t.name])), customFields: Object.fromEntries(config.customFields.map((d) => [d.key, d.label])) }).filter((c) => c.id !== 'q' && !/^(entityId|departmentId|typeId|status):/.test(c.id));
  const hasFilters = !!(q || view !== 'all' || Object.keys(parsed).some((k) => k !== 'q' && k !== 'includeEnded'));
  const colsParam = params.get('cols');
  const columnKeys: RegisterColumn[] = colsParam ? sanitizeColumns(colsParam.split(','), config.customFields) : defaultColumns(budget);

  const clear = () => {
    setText('');
    setParams({}, { replace: true });
  };

  const pick = (row: ContractListItem) => {
    // Under 720px there is no quick look: go straight to the contract.
    if (phone) navigate(`/contracts/${row.id}`);
    // One quick look at a time: a click opens it beneath the row, a second click on that row closes it.
    else update({ sel: peek?.id === row.id ? null : row.id }, true);
  };

  const titleCell = (r: ContractListItem) => (
    <div className="cell-title">
      <button type="button" className="cell-title__btn" title={r.title} aria-label={`${phone ? 'Open' : 'Preview'} ${r.title}`} aria-expanded={phone ? undefined : peek?.id === r.id} aria-controls={peek?.id === r.id ? peekId(r.id) : undefined} onClick={(e) => { e.stopPropagation(); pick(r); }} onDoubleClick={() => navigate(`/contracts/${r.id}`)}>
        {r.title}
      </button>
      <span className="caption cell-title__meta" title={`${r.counterparty} · ${r.typeName}`}>
        {r.counterparty} · {r.typeName}
        <span className="only-sm"> · {statusLabel(r.status)}</span>
      </span>
    </div>
  );
  const pageIds = items.map((i) => i.id);
  const allOnPage = pageIds.length > 0 && pageIds.every((id) => selected.includes(id));
  const selectColumn: Column<ContractListItem> = {
    key: 'select',
    header: (
      <input type="checkbox" className="check__box" aria-label="Select all on this page" checked={allOnPage} onChange={(e) => setSelected(e.target.checked ? [...new Set([...selected, ...pageIds])] : selected.filter((id) => !pageIds.includes(id)))} />
    ),
    width: '44px',
    className: 'col-select hide-phone',
    render: (r) => <input type="checkbox" className="check__box" aria-label={`Select ${r.title}`} checked={selected.includes(r.id)} onClick={(e) => e.stopPropagation()} onChange={(e) => setSelected(e.target.checked ? [...selected, r.id] : selected.filter((x) => x !== r.id))} />,
  };
  // Release 4 (owner item B): a filter in every column header, written to the URL like the rest.
  const applyHeaderFilter = (patch: Partial<ContractFilter>) => {
    const next = filterParams(applyDrill(parsed, patch), params);
    next.delete('page');
    next.delete('sel');
    setParams(next, { replace: true });
  };
  const withFilters = (cols: Column<ContractListItem>[]) =>
    cols.map((c) => {
      const spec = filterSpecFor(c.key, config.customFields);
      const label = typeof c.header === 'string' ? c.header : c.key;
      return spec ? { ...c, filter: <HeaderFilter label={label} spec={spec} filter={parsed} onApply={applyHeaderFilter} scope={{ view, searchActive: !!q.trim() }} /> } : c;
    });
  const configured = withFilters(contractColumns(columnKeys, { title: titleCell, customFields: config.customFields, lookups }));
  // Tablet (720–1000px): no room for five columns. Contract, Notice and Status stay; the entity and
  // the owner are in the record. (A phone shows cards; the CSS hides the extra cells there.)
  const tablet = narrow && !phone;
  const columns = [
    selectColumn,
    ...(tablet ? withFilters(contractColumns(['contract', 'notice', 'status'], { title: titleCell })).map((c) => (c.key === 'contract' ? { ...c, width: undefined } : c)) : configured),
  ];

  const exportButton = (
    <Button variant="secondary" icon="download" loading={exportCsv.isPending} onClick={() => exportCsv.mutate()}>
      Export
    </Button>
  );

  const refs = (xs: { id: string; name: string }[]) => xs.map((x) => ({ value: x.id, label: x.name }));

  return (
    <div className="page rise" style={{ paddingTop: 10 }}>
      <div className="page-head">
        <div className="page-head__text">
          <h1 className="h1">Documents</h1>
          <span className="page-sub">
            {all.data ? (
              `${plural(all.data.total, 'document')} you can see${entityCount ? `, across ${plural(entityCount, 'legal entity', 'legal entities')}` : ''}`
            ) : all.isError ? (
              'Documents you can see'
            ) : (
              <Skeleton width={260} height={16} />
            )}
          </span>
        </div>
      </div>
      {/* Export sits beside "New contract" in the top bar; under 1000px it is in the filter row. */}
      {narrow ? null : <TopBarActions>{exportButton}</TopBarActions>}

      <div className="toolbar toolbar--views">
        <Segmented ariaLabel="Views" options={VIEWS} value={view} onChange={(v) => update({ view: v === 'all' ? null : v, sel: null })} />
        <div className="spacer" />
        {phone ? null : (
          <>
            <ViewsMenu
              params={params}
              columns={columnKeys}
              onApply={(p) => {
                // A view without an entity keeps the entity scope chosen in the top bar.
                if (!p.has('entity')) for (const id of scope.entityIds) p.append('entity', id);
                setParams(p, { replace: false });
              }}
            />
            <Button variant="secondary" size="sm" icon="columns" onClick={() => setChoosing(true)}>
              Columns
            </Button>
          </>
        )}
        <label className="search-pill">
          <span className="sr-only">Search documents</span>
          <Icon name="search" size={15} stroke={2.2} />
          <input type="search" placeholder="Search" value={text} onChange={(e) => setText(e.target.value)} />
        </label>
      </div>
      <div className="toolbar toolbar--chips" role="group" aria-label="Filters">
        <ChipSelect label="Entity" options={refs(lookups.entities)} value={parsed.entityId} onChange={(v) => update({ entity: v, sel: null })} />
        <ChipSelect label="Department" options={refs(lookups.departments)} value={parsed.departmentId} onChange={(v) => update({ department: v, sel: null })} />
        <ChipSelect label={CATEGORY_NAME} options={SIDE_OPTIONS} value={parsed.side} onChange={(v) => changeCategory(v)} />
        <ChipSelect label="Type" options={typeOptions(typesInCategories(lookups.contractTypes, parsed.side))} value={parsed.typeId} onChange={(v) => update({ type: v, sel: null })} />
        <ChipSelect label="Status" options={ALL_STATUSES.map((s) => ({ value: s, label: statusLabel(s) }))} value={parsed.status} onChange={(v) => update({ status: v, sel: null })} />
        {config.tags.length ? <ChipSelect label="Tag" options={config.tags.map((t) => ({ value: t.id, label: t.name }))} value={parsed.tagId} onChange={(v) => update({ tag: v, sel: null })} /> : null}
        {narrow
          ? null
          : config.customFields
              .filter((d) => d.showInFilters && (d.type === 'Choice' || d.type === 'MultiChoice' || d.type === 'YesNo'))
              .map((d) => (
                <ChipSelect key={d.key} label={d.label} options={d.type === 'YesNo' ? [{ value: 'true', label: 'Yes' }, { value: 'false', label: 'No' }] : d.options.map((o) => ({ value: o, label: o }))} value={parsed.cf?.[d.key]} onChange={(v) => update({ [`cf.${d.key}`]: v, sel: null })} />
              ))}
        <select className={`chip only-phone${sort !== 'notice' ? ' chip--on' : ''}`} aria-label="Sort by" value={sort} onChange={(e) => update({ sort: e.target.value === 'notice' ? null : e.target.value })}>
          {SORTS.map((s) => (
            <option key={s.value} value={s.value}>
              Sort: {s.label}
            </option>
          ))}
        </select>
        {narrow ? (
          <>
            <div className="spacer hide-phone" />
            {exportButton}
          </>
        ) : null}
      </div>
      {extraChips.length ? (
        <nav className="crumbs" aria-label="More filters">
          <span className="caption">Also filtered by</span>
          <ol>
            {extraChips.map((c) => (
              <li key={c.id}>
                <span className="crumb">
                  {c.label}
                  <button
                    type="button"
                    aria-label={`Remove ${c.label}`}
                    onClick={() => {
                      const next = filterParams(c.without, params);
                      next.delete('page');
                      setParams(next, { replace: true });
                    }}
                  >
                    <Icon name="x" size={12} stroke={2.6} />
                  </button>
                </span>
              </li>
            ))}
          </ol>
        </nav>
      ) : null}
      {selected.length > 0 && !phone ? <BulkBar ids={selected} onClear={() => setSelected([])} /> : null}
      {choosing ? (
        <ColumnChooser
          columns={columnKeys}
          onClose={() => setChoosing(false)}
          onReset={() => {
            update({ cols: null }, true);
            setChoosing(false);
          }}
          onChange={(c) => {
            update({ cols: c.join(',') }, true);
            setChoosing(false);
          }}
        />
      ) : null}

      <Card clip className="register-card">
        {list.isLoading ? (
          <SkeletonRows rows={8} label="Loading documents" />
        ) : list.isError ? (
          <ErrorState text="The documents could not be loaded." onRetry={() => void list.refetch()} />
        ) : items.length === 0 ? (
          <EmptyState
            icon="search"
            title={hasFilters ? 'No documents match these filters' : 'No documents yet'}
            text={hasFilters ? 'Try another view, or clear the search and filters.' : 'Contracts you have access to show up here.'}
            action={hasFilters ? <Button variant="secondary" size="md" onClick={clear}>Clear filters</Button> : undefined}
          />
        ) : (
          <>
            <div style={{ opacity: list.isPlaceholderData ? 0.6 : 1 }} aria-busy={list.isPlaceholderData}>
              <Table
                fixed
                fit={!phone}
                stickyColumns={phone ? 0 : 2}
                caption="Documents"
                columns={columns}
                rows={items}
                rowKey={(r) => r.id}
                sort={sort}
                onSort={(s) => update({ sort: s === 'notice' ? null : s })}
                onRowClick={pick}
                expandable={phone ? undefined : { key: peek?.id ?? null, id: peekId, render: (r) => <QuickLook key={r.id} item={r} />, onClose: () => update({ sel: null }, true) }}
              />
            </div>
            <div className="pager">
              <span aria-live="polite">
                {(page - 1) * PAGE_SIZE + 1}–{Math.min(page * PAGE_SIZE, total)} of {total}
              </span>
              <div className="spacer" />
              <Button variant="secondary" size="sm" icon="chevronLeft" disabled={page <= 1} onClick={() => update({ page: page - 1 <= 1 ? null : String(page - 1), sel: null }, true)}>
                Previous
              </Button>
              <Button variant="secondary" size="sm" disabled={page >= pages} onClick={() => update({ page: String(page + 1), sel: null }, true)}>
                Next
              </Button>
            </div>
          </>
        )}
      </Card>
      {apiMode === 'mock' ? <p className="caption">Sample data.<span className="hide-phone"> Select a row to preview it.</span></p> : null}
    </div>
  );
}
