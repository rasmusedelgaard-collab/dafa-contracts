import { useEffect, useState } from 'react';
import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { qk, useApi, useLookups } from '../app/context';
import type { ContractFilter, ContractStatus, CounterpartyKind, DataRoomExport, DataRoomInput } from '../api/types';
import { Button, Field, Modal, Pill, ScopePicker, Segmented, TextInput } from '../components';
import { formatDateTime, todayIso } from '../lib/dates';
import type { Chip } from '../lib/drill';
import { formatFileSize, plural, saveBlob, statusLabel } from '../lib/format';
import { COUNTERPARTY_KIND_LABEL, typesInCategories } from '../lib/sides';
import { useFileError } from './fileErrors';

/** Active for a data room = in force today: a contract under notice still binds until it ends. */
const IN_FORCE: ContractStatus[] = ['Active', 'NoticeGiven'];
type StatusChoice = 'overview' | 'inForce' | 'notEnded' | 'all';
/** `CustomerAndSupplier` is not offered: such a record matches both Customer and Supplier. */
const KINDS = (['Supplier', 'Customer', 'Partner', 'Authority', 'Other'] as CounterpartyKind[]).map((k) => ({ id: k, name: COUNTERPARTY_KIND_LABEL[k] }));
const listOf = <T,>(v: T | T[] | undefined): T[] => (v === undefined ? [] : Array.isArray(v) ? v : [v]);

/**
 * "Data room export" for due diligence: the backend builds a zip with an index (CSV), a manifest
 * and the documents of every contract that matches the filter. The UI starts it and polls.
 * It opens with the Overview's filters; type, counterparty type and status can be changed here.
 */
export function DataRoomDialog({ filter, chips, onClose }: { filter: ContractFilter; chips: Chip[]; onClose: () => void }) {
  const api = useApi();
  const fileError = useFileError();
  const client = useQueryClient();
  const lookups = useLookups();
  const [name, setName] = useState(`Due diligence ${todayIso()}`);
  const [documents, setDocuments] = useState<DataRoomInput['documents']>('All');
  const [versions, setVersions] = useState<DataRoomInput['versions']>('Latest');
  const overviewStatuses = listOf(filter.status);
  const [typeIds, setTypeIds] = useState<string[]>(listOf(filter.typeId));
  const [kinds, setKinds] = useState<CounterpartyKind[]>([]);
  const [statusChoice, setStatusChoice] = useState<StatusChoice>(overviewStatuses.length ? 'overview' : filter.includeEnded ? 'all' : 'notEnded');
  const [error, setError] = useState<string>();
  const [started, setStarted] = useState<DataRoomExport | null>(null);

  const exportFilter: ContractFilter = {
    ...filter,
    typeId: typeIds.length ? typeIds : undefined,
    counterpartyKind: kinds.length ? kinds : undefined,
    status: statusChoice === 'overview' ? filter.status : statusChoice === 'inForce' ? IN_FORCE : undefined,
    includeEnded: statusChoice === 'all',
  };
  // The rest of the Overview's filters still apply; type and status are shown as fields below.
  const otherChips = chips.filter((c) => !c.id.startsWith('typeId:') && !c.id.startsWith('status:'));
  const types = typesInCategories(lookups.contractTypes, filter.side).map((t) => ({ id: t.id, name: t.isActive === false ? `${t.name} (inactive)` : t.name }));
  const choice = { filter: exportFilter, documents, versions };
  const estimate = useQuery({ queryKey: [...qk.dataRoom, 'estimate', choice], queryFn: () => api.estimateDataRoomExport(choice), enabled: !started, placeholderData: keepPreviousData });
  const size = estimate.data;
  const blocked = !estimate.isPlaceholderData && !!size && (size.contractCount === 0 || !!size.error);

  const create = useMutation({
    mutationFn: () => api.createDataRoomExport({ name: name.trim(), ...choice }),
    onSuccess: (x) => {
      setStarted(x);
      void client.invalidateQueries({ queryKey: qk.dataRoom });
    },
    onError: (e) => fileError(e, 'The export could not be started. Try again.', () => create.mutate()),
  });
  const poll = useQuery({
    queryKey: [...qk.dataRoom, started?.id],
    queryFn: () => api.getDataRoomExport(started?.id ?? ''),
    enabled: !!started,
    refetchInterval: (q) => (q.state.data?.status === 'Ready' || q.state.data?.status === 'Failed' ? false : 1500),
  });
  const history = useQuery({ queryKey: qk.dataRoom, queryFn: () => api.getDataRoomExports() });
  const current = poll.data ?? started;
  const download = useMutation({
    mutationFn: (id: string) => api.getDataRoomContent(id),
    onSuccess: (f) => saveBlob(f.blob, f.fileName),
    onError: (e, id) => fileError(e, 'The export could not be downloaded. Try again.', () => download.mutate(id)),
  });
  useEffect(() => {
    if (current?.status === 'Ready') void client.invalidateQueries({ queryKey: qk.dataRoom });
  }, [current?.status, client]);

  const submit = () => {
    if (blocked) return;
    if (!name.trim()) return setError('Give the export a name');
    setError(undefined);
    create.mutate();
  };

  return (
    <Modal
      title="Data room export"
      subtitle="A zip with an index of the contracts (CSV), a manifest and their documents, for a buyer's data room."
      onClose={onClose}
      onSubmit={current ? undefined : submit}
      footer={
        current ? (
          <>
            <Button variant="secondary" onClick={onClose}>
              Close
            </Button>
            <Button icon="download" disabled={current.status !== 'Ready'} loading={download.isPending || (current.status !== 'Ready' && current.status !== 'Failed')} onClick={() => download.mutate(current.id)}>
              Download zip
            </Button>
          </>
        ) : (
          <>
            <Button variant="secondary" onClick={onClose}>
              Cancel
            </Button>
            <Button type="submit" loading={create.isPending} disabled={blocked}>
              Create export
            </Button>
          </>
        )
      }
    >
      {current ? (
        <div className="stack" style={{ gap: 12 }} role="status">
          <div className="row-flex" style={{ gap: 10 }}>
            <Pill tone={current.status === 'Ready' ? 'green' : current.status === 'Failed' ? 'red' : 'blue'}>{current.status === 'Ready' ? 'Ready' : current.status === 'Failed' ? 'Failed' : 'Preparing…'}</Pill>
            <strong>{current.name}</strong>
          </div>
          <p className="secondary">
            {plural(current.contractCount, 'document')}, {plural(current.documentCount, 'file')}
            {current.sizeBytes ? `, ${formatFileSize(current.sizeBytes)}` : ''}. {current.error ?? ''}
          </p>
          {current.expiresAt ? <p className="caption">Available until {formatDateTime(current.expiresAt)}.</p> : null}
        </div>
      ) : (
        <div className="stack" style={{ gap: 14 }}>
          {otherChips.length ? (
            <div className="banner tone-blue">
              <strong>Also filtered on Overview:</strong> {otherChips.map((c) => c.label).join(' · ')}
            </div>
          ) : null}
          <Field label="Name" error={error}>
            {(p) => <TextInput {...p} value={name} maxLength={80} onChange={(e) => setName(e.target.value)} />}
          </Field>
          <div className="field">
            <span className="field__label">Status</span>
            <Segmented<StatusChoice>
              mode="radio"
              ariaLabel="Status"
              options={[
                ...(overviewStatuses.length ? [{ value: 'overview' as const, label: `As on Overview (${overviewStatuses.map((s) => statusLabel(s)).join(', ')})` }] : []),
                { value: 'inForce', label: 'Active only' },
                { value: 'notEnded', label: 'All except ended' },
                { value: 'all', label: 'Including ended' },
              ]}
              value={statusChoice}
              onChange={setStatusChoice}
            />
            {statusChoice === 'inForce' ? <span className="field__hint">In force today: status Active or Notice given. Drafts, approvals and ended documents are left out.</span> : null}
          </div>
          <ScopePicker
            legend="Counterparty type"
            allLabel="All counterparty types"
            items={KINDS}
            value={kinds}
            hint={kinds.length ? 'A counterparty that is both customer and supplier counts as either. Documents whose counterparty is not in the counterparty list are left out.' : 'Includes every counterparty.'}
            onChange={(ids) => setKinds(ids as CounterpartyKind[])}
          />
          <ScopePicker legend="Document types" allLabel="All document types" items={types} value={typeIds} hint={typeIds.length ? `${typeIds.length} of ${types.length} chosen.` : 'Includes every document type.'} onChange={setTypeIds} />
          <div className="field">
            <span className="field__label">Documents</span>
            <Segmented mode="radio" ariaLabel="Documents" options={[{ value: 'All', label: 'All documents' }, { value: 'MainOnly', label: 'Main documents only' }, { value: 'None', label: 'Index only' }]} value={documents} onChange={setDocuments} />
          </div>
          <div className="field">
            <span className="field__label">Versions</span>
            <Segmented mode="radio" ariaLabel="Versions" options={[{ value: 'Latest', label: 'Latest version' }, { value: 'All', label: 'All versions' }]} value={versions} onChange={setVersions} />
          </div>
          <div className={`banner ${blocked ? 'tone-amber' : 'tone-blue'}`} role="status" aria-busy={estimate.isFetching} style={{ opacity: estimate.isPlaceholderData ? 0.6 : 1 }}>
            {size ? (
              <>
                <strong>This export:</strong>{' '}
                {size.contractCount === 0
                  ? 'nothing matches these filters.'
                  : `${plural(size.contractCount, 'document')}, ${plural(size.documentCount, 'file')}${size.documentCount ? `, about ${formatFileSize(size.sizeBytes)}` : ''}. ${size.error ?? ''}`}
              </>
            ) : estimate.isError ? (
              'The size could not be calculated. You can still create the export.'
            ) : (
              'Calculating the size…'
            )}
          </div>
          {history.data?.length ? (
            <div className="stack" style={{ gap: 6 }}>
              <span className="field__label">Earlier exports</span>
              {history.data.slice(0, 4).map((x) => (
                <div key={x.id} className="mini-row">
                  <span className="mini-row__a">{x.name}</span>
                  <span className="caption">
                    {formatDateTime(x.createdAt)} · {plural(x.contractCount, 'document')}{' '}
                    {x.status === 'Ready' ? (
                      <button type="button" className="link-btn" onClick={() => download.mutate(x.id)}>
                        Download
                      </button>
                    ) : (
                      x.status
                    )}
                  </span>
                </div>
              ))}
            </div>
          ) : null}
        </div>
      )}
    </Modal>
  );
}
