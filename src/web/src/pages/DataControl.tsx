// Manage > Data control (December 2026): where registered values differ from the DAFA standard or are
// missing, who can fix it, and the documents behind each number. Every document is read once and
// counted here, so each picture filters the others at once. Administrators only; the API enforces it.
import { useEffect, useRef, useState } from 'react';
import { useMutation, useQuery } from '@tanstack/react-query';
import { Link, useSearchParams } from 'react-router-dom';
import type { DataControlField, DataControlItem, StandardRule } from '../api/types';
import { permissions, qk, useApi, useLookups, useMe } from '../app/context';
import { Button, ButtonLink, Card, ChipSelect, EmptyState, ErrorState, Icon, Segmented, SkeletonRows, useToast } from '../components';
import { AskOwnerDialog, DataControlCard } from '../features/DataControlCard';
import { applyFilter, bucketOf, BUCKETS, groupGaps, levelOf, LEVELS, type Bucket, type ControlFilter, type FollowUpState, type GroupBy, type Level } from '../lib/dataControl';
import { ALL_STATUSES, plural, saveBlob, statusLabel } from '../lib/format';
import { CATEGORY_NAME, SIDE_LABEL, SIDE_OPTIONS } from '../lib/sides';
import { describeStandardScope } from '../lib/standard';
import { NoAccess } from './NotFound';

const FIRST = 10;
const MORE = 20;
const GROUPS_SHOWN = 6;

const LEVEL_TEXT: Record<Level, { label: string; sub: string }> = {
  high: { label: 'Act first', sub: 'At least one high deviation' },
  medium: { label: 'Review', sub: 'Only medium or low deviations' },
  gap: { label: 'Complete', sub: 'No deviation, but values are missing' },
  within: { label: 'In order', sub: 'All values within the standard' },
  none: { label: 'Not covered', sub: 'No standard is set for these' },
};
const BUCKET_LABEL: Record<Bucket, string> = { high: 'High deviation', medium: 'Medium or low deviation', gap: 'Not stated or unclear', within: 'Within standard' };
const GROUPS: { value: GroupBy; label: string }[] = [
  { value: 'entity', label: 'Entity' },
  { value: 'department', label: 'Department' },
  { value: 'owner', label: 'Owner' },
];
const FOLLOW_UPS: { value: FollowUpState; label: string }[] = [
  { value: 'none', label: 'Not asked' },
  { value: 'open', label: 'Asked, open' },
  { value: 'overdue', label: 'Overdue' },
  { value: 'done', label: 'Followed up' },
];
/** URL parameter of each filter; clearing the filter removes all of them. */
const FILTER_PARAMS = ['level', 'field', 'result', 'entity', 'department', 'owner', 'side', 'type', 'status', 'followup', 'missing', 'q'];

function readFilter(params: URLSearchParams): ControlFilter {
  const text = (name: string) => params.get(name)?.trim() || undefined;
  const oneOf = <T extends string>(name: string, values: readonly T[]) => values.find((v) => v === params.get(name));
  const field = text('field');
  const bucket = oneOf('result', BUCKETS);
  return {
    level: oneOf('level', LEVELS),
    term: field && bucket ? { field, bucket } : undefined,
    entity: text('entity'),
    department: text('department'),
    owner: text('owner'),
    side: text('side'),
    type: text('type'),
    status: text('status'),
    followUp: oneOf('followup', FOLLOW_UPS.map((f) => f.value)),
    missing: params.get('missing') === '1' || undefined,
    q: text('q'),
  };
}

/** The choices that occur in the documents, by name. */
function choices(items: DataControlItem[], id: 'entityId' | 'departmentId' | 'ownerId' | 'typeId', name: 'entityName' | 'departmentName' | 'ownerName' | 'typeName') {
  return [...new Map(items.map((i) => [i[id], i[name] || 'Unknown']))].map(([value, label]) => ({ value, label })).sort((a, b) => a.label.localeCompare(b.label));
}

function standardText(rules: StandardRule[], field: DataControlField, names: Parameters<typeof describeStandardScope>[1]): string {
  const own = rules.filter((r) => r.isActive && r.field === field.key);
  if (own.length > 2) return `${own.length} rules`;
  return own
    .map((r) => {
      const scope = describeStandardScope(r, names);
      return scope === 'All documents' ? r.standard : `${scope}: ${r.standard.charAt(0).toLowerCase()}${r.standard.slice(1)}`;
    })
    .join(' · ');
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
  const [params, setParams] = useSearchParams();
  const listRef = useRef<HTMLHeadingElement>(null);
  const filter = readFilter(params);
  const by = GROUPS.find((g) => g.value === params.get('by'))?.value ?? 'entity';
  const openId = params.get('sel');
  const signature = JSON.stringify(filter);
  const [more, setMore] = useState({ signature, count: FIRST });
  const shown = more.signature === signature ? more.count : FIRST;
  const [allGroups, setAllGroups] = useState(false);
  const [asking, setAsking] = useState<string | null>(null);

  const update = (changes: Record<string, string | null | undefined>, keepOpen = false) =>
    setParams(
      (prev) => {
        const next = new URLSearchParams(prev);
        if (!keepOpen) next.delete('sel');
        for (const [k, v] of Object.entries(changes)) {
          if (v) next.set(k, v);
          else next.delete(k);
        }
        return next;
      },
      { replace: true },
    );

  // The search box is local state, written to the URL after a short pause.
  const q = params.get('q') ?? '';
  const [text, setText] = useState(q);
  useEffect(() => setText(q), [q]);
  useEffect(() => {
    if (text === q) return;
    const t = window.setTimeout(() => update({ q: text.trim() ? text : null }), 250);
    return () => window.clearTimeout(t);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [text]);

  // Always asked again on opening the page: a changed rule changes the results.
  const data = useQuery({ queryKey: qk.dataControl, queryFn: () => api.admin.getDataControl(), refetchOnMount: 'always' });
  const rules = useQuery({ queryKey: qk.admin('standard-rules'), queryFn: () => api.admin.getStandardRules() });
  const all = data.data?.items ?? [];
  const fields = data.data?.fields ?? [];
  const found = applyFilter(all, filter);
  const exportCsv = useMutation({
    mutationFn: () => api.admin.exportDataControl(found.map((i) => i.id)),
    onSuccess: (file) => {
      saveBlob(file.blob, file.fileName);
      toast.show(`${plural(found.length, 'document')} exported`);
    },
    onError: (e) => toast.error(e, 'The export could not be created. Try again.'),
  });

  const labelOf = (key: string) => fields.find((f) => f.key === key)?.label ?? key;
  const nameOf = (list: { value: string; label: string }[], id: string) => list.find((x) => x.value === id)?.label ?? 'Unknown';
  const entities = choices(all, 'entityId', 'entityName');
  const departments = choices(all, 'departmentId', 'departmentName');
  const owners = choices(all, 'ownerId', 'ownerName');
  const types = choices(all, 'typeId', 'typeName');
  const chips: { label: string; clear: string[] }[] = [
    filter.level ? { label: LEVEL_TEXT[filter.level].label, clear: ['level'] } : null,
    filter.term ? { label: `${labelOf(filter.term.field)}: ${BUCKET_LABEL[filter.term.bucket].toLowerCase()}`, clear: ['field', 'result'] } : null,
    filter.entity ? { label: nameOf(entities, filter.entity), clear: ['entity'] } : null,
    filter.department ? { label: nameOf(departments, filter.department), clear: ['department'] } : null,
    filter.owner ? { label: nameOf(owners, filter.owner), clear: ['owner'] } : null,
    filter.side ? { label: SIDE_LABEL[filter.side as keyof typeof SIDE_LABEL] ?? filter.side, clear: ['side'] } : null,
    filter.type ? { label: nameOf(types, filter.type), clear: ['type'] } : null,
    filter.status ? { label: statusLabel(filter.status), clear: ['status'] } : null,
    filter.followUp ? { label: `Follow-up: ${FOLLOW_UPS.find((f) => f.value === filter.followUp)!.label.toLowerCase()}`, clear: ['followup'] } : null,
    filter.missing ? { label: 'Missing register data', clear: ['missing'] } : null,
    filter.q ? { label: `“${filter.q}”`, clear: ['q'] } : null,
  ].filter((c) => c !== null);
  const clear = (names: string[]) => {
    if (names.includes('q')) setText('');
    update(Object.fromEntries(names.map((n) => [n, null])));
  };
  const toList = () => {
    listRef.current?.focus({ preventScroll: true });
    listRef.current?.scrollIntoView?.({ behavior: window.matchMedia?.('(prefers-reduced-motion: reduce)').matches ? 'auto' : 'smooth', block: 'start' });
  };

  const missing = applyFilter(all, filter, ['missing']).filter((i) => i.missingData.length > 0).length;
  const asked = asking ? all.find((i) => i.id === asking) : undefined;

  return (
    <div className="page rise dc" style={{ paddingTop: 10 }}>
      <div className="page-head">
        <div className="page-head__text">
          <h1 className="h1">Data control</h1>
          <span className="page-sub">
            Registered values compared with <Link to="/settings/dafa-standard">today&apos;s DAFA standard</Link>, drafts and ended documents included
          </span>
        </div>
        <div className="spacer hide-phone" />
        <Button variant="secondary" icon="download" loading={exportCsv.isPending} disabled={found.length === 0} onClick={() => exportCsv.mutate()}>
          Export table
        </Button>
      </div>

      <div className="toolbar toolbar--chips" role="group" aria-label="Filters">
        <label className="search-pill">
          <span className="sr-only">Search documents</span>
          <Icon name="search" size={15} stroke={2.2} />
          <input type="search" placeholder="Search" value={text} onChange={(e) => setText(e.target.value)} />
        </label>
        <ChipSelect label="Entity" options={entities} value={filter.entity} onChange={(v) => update({ entity: v })} />
        <ChipSelect label="Department" options={departments} value={filter.department} onChange={(v) => update({ department: v })} />
        <ChipSelect label="Owner" options={owners} value={filter.owner} onChange={(v) => update({ owner: v })} />
        <ChipSelect label={CATEGORY_NAME} options={SIDE_OPTIONS} value={filter.side} onChange={(v) => update({ side: v, type: null })} />
        <ChipSelect label="Type" options={choices(filter.side ? all.filter((i) => i.side === filter.side) : all, 'typeId', 'typeName')} value={filter.type} onChange={(v) => update({ type: v })} />
        <ChipSelect label="Status" options={ALL_STATUSES.map((s) => ({ value: s, label: statusLabel(s) }))} value={filter.status} onChange={(v) => update({ status: v })} />
        <ChipSelect label="Follow-up" options={FOLLOW_UPS} value={filter.followUp} onChange={(v) => update({ followup: v })} />
      </div>

      {data.isLoading ? (
        <Card pad>
          <SkeletonRows rows={8} label="Loading documents" />
        </Card>
      ) : data.isError ? (
        <Card pad>
          <ErrorState text="The documents could not be loaded." onRetry={() => void data.refetch()} />
        </Card>
      ) : all.length === 0 ? (
        <Card pad>
          <EmptyState icon="doc" title="No documents yet" text="Registered documents show up here." />
        </Card>
      ) : fields.length === 0 ? (
        <Card pad>
          <EmptyState icon="gear" title="No DAFA standard is set" text="Add the rules that documents are compared with." action={<ButtonLink to="/settings/dafa-standard">Set the DAFA standard</ButtonLink>} />
        </Card>
      ) : (
        <>
          {chips.length ? (
            <div className="dc-active" role="region" aria-label="Active filters">
              <strong aria-live="polite">
                {found.length} of {plural(all.length, 'document')}
              </strong>
              {chips.map((c) => (
                <button key={c.clear[0]} type="button" className="dc-chip" aria-label={`Remove filter ${c.label}`} onClick={() => clear(c.clear)}>
                  <span>{c.label}</span>
                  <Icon name="x" size={13} stroke={2.4} />
                </button>
              ))}
              <Button variant="secondary" size="sm" icon="x" onClick={() => clear(FILTER_PARAMS)}>
                Clear filter
              </Button>
              <div className="spacer" />
              {found.length ? (
                <Button size="sm" onClick={toList}>
                  See {plural(found.length, 'document')}
                </Button>
              ) : null}
            </div>
          ) : null}

          <Summary items={all} filter={filter} fields={fields} missing={missing} onPick={(level) => update({ level: filter.level === level ? null : level })} onMissing={() => update({ missing: filter.missing ? null : '1' })} />

          <div className="dc-cols">
            <Card className="dc-panel" aria-labelledby="dc-terms-title">
              <div>
                <h2 className="dc-h2" id="dc-terms-title">
                  Which terms cause it
                </h2>
                <p className="caption">Select a part of a bar to see those documents.</p>
              </div>
              <ul className="dc-legend">
                {BUCKETS.map((b) => (
                  <li key={b}>
                    <span className={`dc-key dc-fill--${b}`} />
                    {BUCKET_LABEL[b]}
                  </li>
                ))}
              </ul>
              {fields.map((f) => (
                <TermBar
                  key={f.key}
                  field={f}
                  standard={standardText(rules.data ?? [], f, lookups)}
                  items={applyFilter(all, filter, ['term'])}
                  picked={filter.term?.field === f.key ? filter.term.bucket : undefined}
                  onPick={(b) => update(b ? { field: f.key, result: b } : { field: null, result: null })}
                />
              ))}
            </Card>

            <Card className="dc-panel" aria-labelledby="dc-who-title">
              <div>
                <h2 className="dc-h2" id="dc-who-title">
                  Who can fix it
                </h2>
                <p className="caption">Terms that deviate or lack a value.</p>
              </div>
              <Segmented block ariaLabel="Group by" options={GROUPS} value={by} onChange={(v) => { setAllGroups(false); update({ by: v === 'entity' ? null : v }, true); }} />
              <Groups items={applyFilter(all, filter, [by])} by={by} filter={filter} all={allGroups} onAll={() => setAllGroups(!allGroups)} onPick={(id) => update({ [by]: filter[by] === id ? null : id })} />
            </Card>
          </div>

          <section className="dc-list" aria-labelledby="dc-list-title">
            <h2 className="dc-h2 dc-list__title" id="dc-list-title" ref={listRef} tabIndex={-1}>
              {plural(found.length, 'document')}
            </h2>
            {found.length === 0 ? (
              <Card pad>
                <EmptyState icon="search" title="No documents match these filters" text="Remove a filter to see more." action={<Button variant="secondary" size="md" onClick={() => clear(FILTER_PARAMS)}>Clear filter</Button>} />
              </Card>
            ) : (
              <ul className="dc-docs">
                {found.slice(0, shown).map((i) => (
                  <DataControlCard key={i.id} item={i} fields={fields} open={openId === i.id} onToggle={() => update({ sel: openId === i.id ? null : i.id }, true)} onAsk={() => setAsking(i.id)} />
                ))}
              </ul>
            )}
            {found.length > shown ? (
              <Button variant="secondary" block onClick={() => setMore({ signature, count: shown + MORE })}>
                Show {Math.min(MORE, found.length - shown)} more of {found.length - shown}
              </Button>
            ) : null}
          </section>
        </>
      )}
      {asked ? <AskOwnerDialog item={asked} fields={fields} onClose={() => setAsking(null)} /> : null}
    </div>
  );
}

/** The headline, and the documents by what they call for. */
function Summary({ items, filter, fields, missing, onPick, onMissing }: { items: DataControlItem[]; filter: ControlFilter; fields: DataControlField[]; missing: number; onPick: (level: Level) => void; onMissing: () => void }) {
  const base = applyFilter(items, filter, ['level', 'term']);
  const differ = base.filter((i) => ['high', 'medium'].includes(levelOf(i))).length;
  const gaps = fields.map((f) => ({ label: f.label, n: applyFilter(base, { term: { field: f.key, bucket: 'gap' } }).length })).sort((a, b) => b.n - a.n)[0];
  const forTiles = applyFilter(items, filter, ['level']);
  const tiles = LEVELS.map((level) => ({ level, n: forTiles.filter((i) => levelOf(i) === level).length })).filter((t) => t.level !== 'none' || t.n > 0 || filter.level === 'none');
  return (
    <Card className="dc-panel dc-summary" aria-label="Summary">
      <div>
        <h2 className="dc-headline">
          {differ} of {plural(base.length, 'document')} {differ === 1 ? 'differs' : 'differ'} from the DAFA standard
        </h2>
        <p className="secondary">{gaps?.n ? `The largest data gap is ${gaps.label.toLowerCase()}: not stated or unclear in ${plural(gaps.n, 'document')}.` : 'No values are missing.'}</p>
      </div>
      <div className="dc-strip" aria-hidden="true">
        {tiles.filter((t) => t.n > 0).map((t) => (
          <span key={t.level} className={`dc-fill--${t.level}${filter.level && filter.level !== t.level ? ' dc-dim' : ''}`} style={{ flexGrow: t.n }} />
        ))}
      </div>
      <div className="dc-tiles" role="group" aria-label="Documents by what they call for">
        {tiles.map((t) => (
          <button key={t.level} type="button" className="dc-tile" aria-pressed={filter.level === t.level} onClick={() => onPick(t.level)}>
            <span className="dc-tile__top">
              <span className={`dc-key dc-fill--${t.level}`} />
              <span className="dc-tile__n">{t.n}</span>
              <span className="dc-tile__label">{LEVEL_TEXT[t.level].label}</span>
            </span>
            <span className="caption">{LEVEL_TEXT[t.level].sub}</span>
          </button>
        ))}
      </div>
      {missing > 0 || filter.missing ? (
        <button type="button" className="dc-link" aria-pressed={!!filter.missing} onClick={onMissing}>
          {plural(missing, 'document')} also {missing === 1 ? 'lacks' : 'lack'} register data, such as an owner or a notice period
        </button>
      ) : null}
    </Card>
  );
}

function TermBar({ field, standard, items, picked, onPick }: { field: DataControlField; standard: string; items: DataControlItem[]; picked: Bucket | undefined; onPick: (b: Bucket | null) => void }) {
  const counts = { high: 0, medium: 0, gap: 0, within: 0 };
  for (const i of items) for (const c of i.checks) if (c.field === field.key) counts[bucketOf(c)] += 1;
  const parts = BUCKETS.filter((b) => counts[b] > 0 || picked === b);
  return (
    <div className="dc-term-bar" role="group" aria-label={field.label}>
      <div className="dc-term-bar__head">
        <strong>{field.label}</strong>
        <span className="caption">{standard}</span>
      </div>
      {parts.length ? (
        <div className="dc-bar">
          {parts.map((b) => {
            const label = `${field.label}: ${plural(counts[b], 'document')}, ${BUCKET_LABEL[b].toLowerCase()}`;
            return (
              <button key={b} type="button" className={`dc-bar__part dc-fill--${b}`} style={{ flexGrow: counts[b] }} aria-pressed={picked === b} aria-label={label} title={label} onClick={() => onPick(picked === b ? null : b)}>
                <span>{counts[b]}</span>
              </button>
            );
          })}
        </div>
      ) : (
        <p className="caption">Not covered by a rule in this selection.</p>
      )}
    </div>
  );
}

function Groups({ items, by, filter, all, onAll, onPick }: { items: DataControlItem[]; by: GroupBy; filter: ControlFilter; all: boolean; onAll: () => void; onPick: (id: string) => void }) {
  const groups = groupGaps(items, by, filter.term?.bucket === 'within' ? undefined : filter.term);
  const top = groups[0]?.terms ?? 1;
  if (groups.length === 0) return <p className="secondary">Nothing to fix in this selection.</p>;
  return (
    <>
      <div className="dc-groups">
        {groups.slice(0, all ? undefined : GROUPS_SHOWN).map((g) => (
          <button key={g.id} type="button" className="dc-group" aria-pressed={filter[by] === g.id} onClick={() => onPick(g.id)}>
            <span className="dc-group__head">
              <strong>{g.name}</strong>
              <span className="caption">
                {plural(g.terms, 'term')}, {plural(g.documents, 'document')}
              </span>
            </span>
            <span className="dc-group__bar" style={{ width: `${Math.max(4, (100 * g.terms) / top)}%` }} aria-hidden="true">
              {(['high', 'medium', 'gap'] as const).filter((b) => g.parts[b] > 0).map((b) => (
                <span key={b} className={`dc-fill--${b}`} style={{ flexGrow: g.parts[b] }} />
              ))}
            </span>
          </button>
        ))}
      </div>
      {groups.length > GROUPS_SHOWN ? (
        <Button variant="ghost" size="md" onClick={onAll}>
          {all ? 'Show fewer' : `Show all ${groups.length}`}
        </Button>
      ) : null}
    </>
  );
}
