import { useRef, useState } from 'react';
import { useMutation, useQuery } from '@tanstack/react-query';
import { qk, useApi, useAppConfig, useInvalidateContracts, useLookups } from '../../app/context';
import { fieldError, fieldErrors } from '../../lib/errors';
import type { ContractDetail, DocumentKind, DocumentVersionStatus, LinkKind, Obligation, SubmitInput } from '../../api/types';
import { groupDocuments, likelySeries, suggestFromFileName } from '../../lib/documents';
import { Button, Field, Modal, Segmented, Select, Skeleton, TextInput, useToast } from '../../components';
import { ContractForm } from '../../features/ContractForm';
import { formatDateTime, isIsoDate, todayIso } from '../../lib/dates';
import { RoutePreview } from '../../features/Approval';
import { reasonErrors, StandardFlags } from '../../features/Standard';
import { missingReasons, reasonKey } from '../../lib/standard';
import { formatFileSize, formatMoney, toDkk } from '../../lib/format';
import { LOCKED_MESSAGE, UPLOAD_ACCEPT, UPLOAD_HINT, uploadError } from '../../lib/uploads';
import { draftToInput, fieldsToDraft, hasErrors, parseWhole, validateDraft, type ContractDraft, type DraftErrors } from '../../lib/validation';
import { PersonPicker } from '../../features/Pickers';
import { useFileError } from '../../features/fileErrors';

interface DialogProps {
  contract: ContractDetail;
  onClose: () => void;
}

/** Maps RFC 7807 `errors` from the API back onto form fields. */
function serverErrors(e: unknown): DraftErrors {
  return fieldErrors(e) as DraftErrors;
}

export function EditDetailsDialog({ contract, onClose }: DialogProps) {
  const api = useApi();
  const toast = useToast();
  const invalidate = useInvalidateContracts();
  const config = useAppConfig();
  const lookups = useLookups();
  // Review finding H2: a contract without a master counterparty can still be edited and saved.
  // December 2026: list fields take a value from the list; the contract's stored value stays valid until changed.
  const rules = {
    customFields: config.customFields,
    fieldRules: config.fieldRules,
    enforceRequired: contract.status === 'Draft',
    counterpartyOptional: !contract.supplierId,
    choices: { paymentTerms: (lookups.paymentTerms ?? []).map((t) => t.name), currencies: lookups.currencies, keep: { paymentTerms: contract.paymentTerms, currency: contract.currency } },
  };
  const [draft, setDraft] = useState<ContractDraft>(() => fieldsToDraft(contract));
  const [errors, setErrors] = useState<DraftErrors>({});
  const [tried, setTried] = useState(false);

  const save = useMutation({
    mutationFn: () => api.updateContract(contract.id, draftToInput(draft)),
    onSuccess: async () => {
      await invalidate();
      toast.show('Details saved');
      onClose();
    },
    onError: (e) => {
      setErrors(serverErrors(e));
      toast.error(e);
    },
  });

  const onPatch = (patch: Partial<ContractDraft>) => {
    const next = { ...draft, ...patch };
    setDraft(next);
    if (tried) setErrors(validateDraft(next, [], rules));
  };

  const submit = () => {
    setTried(true);
    const found = validateDraft(draft, [], rules);
    setErrors(found);
    if (hasErrors(found)) {
      toast.error(null, `Check the ${Object.keys(found).length === 1 ? 'field' : 'fields'} marked in red.`);
      return;
    }
    save.mutate();
  };

  return (
    <Modal
      wide
      title="Edit details"
      subtitle={`${contract.title} · ${contract.contractNo}`}
      onClose={onClose}
      onSubmit={submit}
      footer={
        <>
          <Button variant="secondary" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" loading={save.isPending}>
            Save changes
          </Button>
        </>
      }
    >
      {contract.lockedFields.length > 0 ? <p className="banner tone-amber">{LOCKED_MESSAGE}</p> : null}
      <ContractForm flat checkStandard={contract.status === 'Draft'} showTags={contract.canTag ?? contract.canEdit} draft={draft} errors={errors} onPatch={onPatch} lockedFields={contract.lockedFields} storedCounterparty={contract.supplierId ? null : contract.counterparty} />
    </Modal>
  );
}

/** Confirms "Submit for approval" on a draft and shows who will approve, as the New contract flow does. */
export function SubmitDialog({ contract, submitting, onSubmit, onClose }: DialogProps & { submitting: boolean; onSubmit: (input: SubmitInput) => void }) {
  const api = useApi();
  // December 2026: a value outside the DAFA standard may need a reason before the document is submitted.
  const flags = contract.deviations.filter((d) => d.result === 'Outside');
  const [reasons, setReasons] = useState<Record<string, string>>(() => Object.fromEntries(flags.filter((d) => d.field).map((d) => [d.field!, d.reason ?? ''])));
  const [errors, setErrors] = useState<DraftErrors>({});
  const submit = () => {
    const missing = missingReasons(flags, reasons);
    setErrors(reasonErrors(missing));
    if (missing.length > 0) {
      window.setTimeout(() => document.querySelector<HTMLElement>('.modal [aria-invalid="true"]')?.focus(), 0);
      return;
    }
    onSubmit({ deviationReasons: reasons });
  };
  // The approval value is the larger of total and annual value, in DKK.
  const query = { entityId: contract.entityId, typeId: contract.typeId, departmentId: contract.departmentId, value: Math.round(toDkk(Math.max(contract.totalValue ?? 0, contract.annualValue ?? 0), contract.currency)) };
  const preview = useQuery({ queryKey: qk.approvalPreview(query), queryFn: () => api.previewApproval(query) });
  const missing = contract.missingData;
  return (
    <Modal
      title="Submit for approval"
      subtitle={`${contract.title} · ${contract.contractNo}`}
      onClose={onClose}
      onSubmit={submit}
      footer={
        <>
          <Button variant="secondary" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" loading={submitting} disabled={missing.length > 0} data-autofocus="">
            Submit for approval
          </Button>
        </>
      }
    >
      {missing.length > 0 ? <p className="banner tone-amber">Complete the contract before you submit it. Missing: {missing.join(', ').toLowerCase()}.</p> : null}
      <p className="secondary">From submission on, the key terms are locked. Only an administrator can change them, or the contract comes back to you as a draft if an approver rejects it. A new version of an approved document needs a reason, which is kept in the audit log.</p>
      {flags.length > 0 ? (
        <div className="stack" style={{ gap: 10 }}>
          <h3 className="card-title">Outside the DAFA standard</h3>
          <StandardFlags
            items={flags}
            reasons={reasons}
            errors={errors}
            onReason={(field, reason) => {
              setReasons((r) => ({ ...r, [field]: reason }));
              setErrors(({ [reasonKey(field)]: _done, ...rest }) => rest);
            }}
          />
        </div>
      ) : null}
      <div className="stack" style={{ gap: 10 }}>
        <h3 className="card-title">Approval route</h3>
        <RoutePreview preview={preview.data} loading={preview.isLoading} />
        <span className="caption">From the approval rules in Settings, for a value of {formatMoney(query.value, 'DKK')}.</span>
      </div>
    </Modal>
  );
}

const SIGN_METHODS = ['Signed by both parties', 'E-signature', 'Wet ink, scanned', 'Signed by the counterparty only'];

export function SignDialog({ contract, onClose }: DialogProps) {
  const api = useApi();
  const toast = useToast();
  const invalidate = useInvalidateContracts();
  const [signedDate, setSignedDate] = useState(todayIso());
  const [method, setMethod] = useState(SIGN_METHODS[0] ?? '');
  const [error, setError] = useState<string>();

  const save = useMutation({
    mutationFn: () => api.signContract(contract.id, { signedDate, method }),
    onSuccess: async () => {
      await invalidate();
      toast.show('Marked as signed. The contract is now active');
      onClose();
    },
    onError: (e) => {
      // A date the server refuses is shown at the field, like the client-side checks.
      const atDate = fieldError(e, 'signedDate');
      if (atDate) setError(atDate.replace(/\.$/, ''));
      else toast.error(e);
    },
  });

  const submit = () => {
    if (!isIsoDate(signedDate)) return setError('Enter the date the contract was signed');
    if (signedDate > todayIso()) return setError('The signing date cannot be in the future');
    setError(undefined);
    save.mutate();
  };

  return (
    <Modal
      title="Record manual signature"
      subtitle="The contract becomes active and reminders start. Upload the signed copy under Documents."
      onClose={onClose}
      onSubmit={submit}
      footer={
        <>
          <Button variant="secondary" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" loading={save.isPending}>
            Record signature
          </Button>
        </>
      }
    >
      <Field label="Signed on" error={error}>
        {(p) => <TextInput {...p} type="date" max={todayIso()} value={signedDate} onChange={(e) => setSignedDate(e.target.value)} />}
      </Field>
      <Field label="How it was signed">{(p) => <Select {...p} value={method} onChange={(e) => setMethod(e.target.value)} options={SIGN_METHODS.map((m) => ({ value: m, label: m }))} />}</Field>
    </Modal>
  );
}

const DOC_KINDS: { value: DocumentKind; label: string }[] = [
  { value: 'Main', label: 'Main document' },
  { value: 'Appendix', label: 'Appendix' },
  { value: 'Amendment', label: 'Amendment' },
  { value: 'Other', label: 'Other' },
];

const STATUSES: { value: DocumentVersionStatus; label: string }[] = [
  { value: 'Draft', label: 'Draft' },
  { value: 'Final', label: 'Final' },
  { value: 'Signed', label: 'Signed' },
];

type UploadMode = 'new' | 'version';

/**
 * December 2026: a file is either a new document of the record (main document, Appendix n, Amendment n,
 * other) or a new version of one that is there. The file name decides nothing; the dialog suggests the
 * likely document. Everyone who can see the record may upload (owner decision, December 2026). From
 * submission on, a new version of the main document or an appendix needs a reason and is audited.
 */
export function UploadDialog({ contract, onClose, seriesId: presetSeries }: DialogProps & { seriesId?: string }) {
  const api = useApi();
  const toast = useToast();
  const fileError = useFileError();
  const invalidate = useInvalidateContracts();
  const inputRef = useRef<HTMLInputElement>(null);
  const submitted = contract.status !== 'Draft';
  const series = groupDocuments(contract.documents).filter((s) => s.kind !== 'ApprovalLog');
  const versionable = series;
  const hasMain = series.some((s) => s.kind === 'Main');
  const kinds = DOC_KINDS.filter((k) => k.value !== 'Main' || !hasMain);

  const [file, setFile] = useState<File | null>(null);
  const [mode, setMode] = useState<UploadMode>(presetSeries ? 'version' : 'new');
  const [seriesId, setSeriesId] = useState(presetSeries ?? versionable[0]?.seriesId ?? '');
  const [suggested, setSuggested] = useState<string | null>(null);
  const [kind, setKind] = useState<DocumentKind>(kinds.some((k) => k.value === 'Main') ? 'Main' : submitted ? 'Amendment' : 'Appendix');
  const [number, setNumber] = useState('');
  const [title, setTitle] = useState('');
  const [titleTouched, setTitleTouched] = useState(false);
  const [amends, setAmends] = useState('');
  const [status, setStatus] = useState<DocumentVersionStatus>('Final');
  const [validFrom, setValidFrom] = useState('');
  const [changeNote, setChangeNote] = useState('');
  const [errors, setErrors] = useState<{ file?: string; seriesId?: string; number?: string; changeNote?: string }>({});

  const target = series.find((s) => s.seriesId === seriesId);
  const numbered = kind === 'Appendix' || kind === 'Amendment';
  const nextNumber = (k: string) => Math.max(0, ...series.filter((s) => s.kind === k && s.number).map((s) => s.number!)) + 1;
  const targetLocked = mode === 'version' && !!target && submitted && (target.kind === 'Main' || target.kind === 'Appendix');

  const pick = (picked: File | null) => {
    setFile(picked);
    setErrors((e) => ({ ...e, file: picked ? (uploadError(picked) ?? undefined) : undefined }));
    if (!picked) return;
    const fromName = suggestFromFileName(picked.name);
    if (!titleTouched) setTitle(fromName.title);
    if (fromName.number && !series.some((s) => s.kind === kind && s.number === fromName.number)) setNumber(String(fromName.number));
    // Suggest the document this is likely a version of (not when the dialog was opened for one).
    if (!presetSeries) {
      const likely = likelySeries(picked.name, versionable);
      setSuggested(likely?.seriesId ?? null);
      if (likely) {
        setMode('version');
        setSeriesId(likely.seriesId);
      }
    }
  };

  const save = useMutation({
    mutationFn: (f: File) => {
      if (mode === 'version' && target) {
        return api.uploadDocument(contract.id, f, target.kind as DocumentKind, {
          seriesId: target.seriesId,
          status,
          validFrom: validFrom || undefined,
          changeNote: changeNote.trim(),
        });
      }
      return api.uploadDocument(contract.id, f, kind, {
        number: numbered && number ? Number(number) : undefined,
        title: title.trim() || undefined,
        status,
        validFrom: validFrom || undefined,
        changeNote: changeNote.trim() || undefined,
        amendsSeriesId: kind === 'Amendment' && amends ? amends : undefined,
      });
    },
    onSuccess: async (_d, f) => {
      await invalidate();
      toast.show(mode === 'version' && target ? `${target.label}: version uploaded` : `${f.name} uploaded`);
      onClose();
    },
    onError: (e, f) => fileError(e, 'The file could not be uploaded. Try again.', () => save.mutate(f)),
  });

  const submit = () => {
    const found: typeof errors = {};
    const fileProblem = uploadError(file);
    if (fileProblem || !file) found.file = fileProblem ?? 'Choose a file';
    if (mode === 'version' && !target) found.seriesId = 'Choose the document this is a new version of';
    if (mode === 'version' && !changeNote.trim()) found.changeNote = 'Say in a line what changed in this version';
    if (mode === 'new' && numbered && number && !/^\d{1,3}$/.test(number.trim())) found.number = 'Enter a whole number from 1 to 999';
    setErrors(found);
    if (Object.keys(found).length > 0 || !file) return;
    save.mutate(file);
  };

  const modes = [
    { value: 'new' as const, label: 'New document' },
    { value: 'version' as const, label: 'New version' },
  ];

  return (
    <Modal
      title={mode === 'version' && target ? `New version of ${target.label}` : 'Upload a document'}
      subtitle={contract.title}
      onClose={onClose}
      onSubmit={submit}
      footer={
        <>
          <Button variant="secondary" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" icon="upload" loading={save.isPending}>
            Upload
          </Button>
        </>
      }
    >
      <Field label="File" error={errors.file} hint={file ? `${file.name} · ${formatFileSize(file.size)}` : UPLOAD_HINT}>
        {(p) => (
          <input
            {...p}
            ref={inputRef}
            type="file"
            className="input"
            style={{ padding: '9px 14px', height: 'auto' }}
            accept={UPLOAD_ACCEPT}
            onChange={(e) => pick(e.target.files?.[0] ?? null)}
          />
        )}
      </Field>
      {versionable.length > 0 && !presetSeries ? (
        <Field label="What is this file?" hint={suggested && mode === 'version' && suggested === seriesId ? 'Suggested from the file name. Change it if it is wrong.' : undefined}>
          {() => <Segmented options={modes} value={mode} onChange={setMode} ariaLabel="What is this file?" block />}
        </Field>
      ) : null}
      {mode === 'version' ? (
        <>
          {!presetSeries ? (
            <Field label="Document" error={errors.seriesId}>
              {(p) => (
                <Select
                  {...p}
                  value={seriesId}
                  onChange={(e) => setSeriesId(e.target.value)}
                  options={versionable.map((s) => ({ value: s.seriesId, label: `${s.label} (now v${s.current.version})` }))}
                />
              )}
            </Field>
          ) : null}
          {targetLocked ? (
            <p className="caption" role="note">
              This document was approved. Say why it changes; the reason is kept in the audit log.
            </p>
          ) : null}
          <Field label="What changed" error={errors.changeNote}>
            {(p) => <TextInput {...p} value={changeNote} maxLength={500} onChange={(e) => setChangeNote(e.target.value)} placeholder="For example: New prices from 1 January" />}
          </Field>
        </>
      ) : (
        <>
          <Field
            label="Document type"
            hint={submitted ? 'To change an approved document, upload a new version of it, or add an amendment.' : undefined}
          >
            {(p) => (
              <Select
                {...p}
                value={kind}
                onChange={(e) => {
                  const k = e.target.value as DocumentKind;
                  setKind(k);
                  if ((k === 'Appendix' || k === 'Amendment') && !number) setNumber(String(nextNumber(k)));
                }}
                options={kinds}
              />
            )}
          </Field>
          <div className="form-grid form-grid--flat">
            {numbered ? (
              <Field label="Number" error={errors.number} hint={`Next free: ${nextNumber(kind)}`}>
                {(p) => <TextInput {...p} inputMode="numeric" value={number} onChange={(e) => setNumber(e.target.value)} placeholder={String(nextNumber(kind))} />}
              </Field>
            ) : null}
            <Field label="Title" optional hint="Taken from the file name when empty.">
              {(p) => (
                <TextInput
                  {...p}
                  value={title}
                  maxLength={200}
                  onChange={(e) => {
                    setTitle(e.target.value);
                    setTitleTouched(true);
                  }}
                  placeholder="For example: SLA"
                />
              )}
            </Field>
          </div>
          {kind === 'Amendment' && series.length > 0 ? (
            <Field label="Amends" optional>
              {(p) => <Select {...p} value={amends} onChange={(e) => setAmends(e.target.value)} placeholder="Not a specific document" options={series.map((s) => ({ value: s.seriesId, label: s.label }))} />}
            </Field>
          ) : null}
        </>
      )}
      <div className="form-grid form-grid--flat">
        <Field label="Status" hint={status === 'Draft' ? 'A draft does not replace a final or signed version.' : undefined}>
          {() => <Segmented options={STATUSES} value={status} onChange={setStatus} ariaLabel="Status" block />}
        </Field>
        <Field label="Valid from" optional hint="Leave empty: from today.">
          {(p) => <TextInput {...p} type="date" value={validFrom} onChange={(e) => setValidFrom(e.target.value)} />}
        </Field>
      </div>
    </Modal>
  );
}

const SET_REASON: Record<string, string> = {
  Upload: 'Document added',
  NewVersion: 'New version',
  Signed: 'Signed',
  Amendment: 'Amendment added',
  Migration: 'Starting point',
};

/** December 2026: which version of each document applied on a date, and the history of document sets. */
export function DocumentSetsDialog({ contract, onClose }: DialogProps) {
  const api = useApi();
  const [asAt, setAsAt] = useState(todayIso());
  const valid = useQuery({
    queryKey: ['valid-documents', contract.id, asAt],
    queryFn: () => api.getValidDocuments(contract.id, asAt),
    enabled: isIsoDate(asAt),
  });
  const sets = useQuery({ queryKey: ['document-sets', contract.id], queryFn: () => api.getDocumentSets(contract.id) });
  return (
    <Modal
      title="Document sets"
      subtitle={contract.title}
      onClose={onClose}
      wide
      footer={
        <Button variant="secondary" onClick={onClose}>
          Close
        </Button>
      }
    >
      <Field label="Documents valid on" hint="The final or signed version of each document that had taken effect on that date.">
        {(p) => <TextInput {...p} type="date" value={asAt} onChange={(e) => setAsAt(e.target.value)} />}
      </Field>
      {valid.isLoading ? (
        <Skeleton height={60} />
      ) : valid.data && valid.data.length > 0 ? (
        <table className="table" aria-label={`Documents valid on ${asAt}`}>
          <thead>
            <tr>
              <th>Document</th>
              <th>Version</th>
              <th>File</th>
            </tr>
          </thead>
          <tbody>
            {valid.data.map((d) => (
              <tr key={d.id}>
                <td>{d.label}</td>
                <td style={{ whiteSpace: 'nowrap' }}>
                  v{d.version} · {d.status}
                </td>
                <td>{d.name}</td>
              </tr>
            ))}
          </tbody>
        </table>
      ) : (
        <p className="caption">No final or signed document had taken effect on that date.</p>
      )}
      <h3 className="h3" style={{ marginTop: 20 }}>
        History
      </h3>
      {sets.isLoading ? (
        <Skeleton height={80} />
      ) : (
        <ol aria-label="Document set history" style={{ listStyle: 'none', padding: 0, margin: 0 }}>
          {(sets.data ?? []).map((s) => (
            <li key={s.id} className="list-row" style={{ display: 'block' }}>
              <strong>
                Set {s.number} · {SET_REASON[s.reason] ?? s.reason}
              </strong>
              {s.isBaseline ? <span className="caption"> · baseline</span> : null}
              <div className="caption">
                {formatDateTime(s.createdAt)} · {s.createdBy}
                {s.note ? ` · ${s.note}` : ''}
              </div>
              <div className="caption">{s.items.map((i) => `${i.label} v${i.version}`).join(' · ') || 'No documents'}</div>
            </li>
          ))}
        </ol>
      )}
    </Modal>
  );
}

export function ObligationDialog({ contract, obligation, onClose }: DialogProps & { obligation: Obligation | null }) {
  const api = useApi();
  const toast = useToast();
  const invalidate = useInvalidateContracts();
  const [description, setDescription] = useState(obligation?.description ?? '');
  const [dueDate, setDueDate] = useState(obligation?.dueDate ?? '');
  const [frequency, setFrequency] = useState(obligation?.frequencyMonths ? String(obligation.frequencyMonths) : '');
  const [responsibleId, setResponsibleId] = useState(obligation?.responsibleId ?? contract.responsibleId ?? contract.ownerId);
  const [errors, setErrors] = useState<{ description?: string; frequency?: string; responsibleId?: string }>({});

  const save = useMutation({
    mutationFn: () => {
      const input = { description: description.trim(), dueDate: dueDate || null, frequencyMonths: parseWhole(frequency), responsibleId };
      return obligation ? api.updateObligation(obligation.id, input) : api.createObligation(contract.id, input);
    },
    onSuccess: async () => {
      await invalidate();
      toast.show(obligation ? 'Task or obligation saved' : 'Task or obligation added');
      onClose();
    },
    onError: (e) => toast.error(e),
  });

  const submit = () => {
    const months = parseWhole(frequency);
    const found: typeof errors = {};
    if (!description.trim()) found.description = 'Describe what has to be done';
    if (months !== null && (Number.isNaN(months) || months < 1)) found.frequency = 'Enter a whole number of months, or leave it empty';
    if (!responsibleId) found.responsibleId = 'Choose who is responsible';
    setErrors(found);
    if (Object.keys(found).length === 0) save.mutate();
  };

  return (
    <Modal
      title={obligation ? 'Edit task or obligation' : 'Add task or obligation'}
      subtitle={contract.title}
      onClose={onClose}
      onSubmit={submit}
      footer={
        <>
          <Button variant="secondary" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" loading={save.isPending}>
            {obligation ? 'Save' : 'Add task or obligation'}
          </Button>
        </>
      }
    >
      <Field label="What has to be done" error={errors.description}>
        {(p) => <TextInput {...p} value={description} onChange={(e) => setDescription(e.target.value)} placeholder="For example: Send the annual volume report" />}
      </Field>
      <div className="form-grid form-grid--flat">
        <Field label="Due date" optional hint="A reminder goes out 14 days before.">
          {(p) => <TextInput {...p} type="date" value={dueDate} onChange={(e) => setDueDate(e.target.value)} />}
        </Field>
        <Field label="Repeats every (months)" optional error={errors.frequency}>
          {(p) => <TextInput {...p} inputMode="numeric" value={frequency} onChange={(e) => setFrequency(e.target.value)} placeholder="12" />}
        </Field>
      </div>
      <Field label="Responsible" error={errors.responsibleId}>
        {(p) => <PersonPicker {...p} value={responsibleId || null} clearLabel="Clear responsible" onChange={(id) => setResponsibleId(id ?? '')} />}
      </Field>
    </Modal>
  );
}

// eslint-disable-next-line react-refresh/only-export-components
export const LINK_KINDS: { value: LinkKind; label: string }[] = [
  { value: 'Related', label: 'Related document' },
  { value: 'Amendment', label: 'This is an amendment to it' },
  { value: 'Appendix', label: 'This is an appendix to it' },
  { value: 'Framework', label: 'It is the framework for this' },
];

export function LinkDialog({ contract, onClose }: DialogProps) {
  const api = useApi();
  const toast = useToast();
  const invalidate = useInvalidateContracts();
  const [q, setQ] = useState('');
  const [toId, setToId] = useState('');
  const [kind, setKind] = useState<LinkKind>('Related');
  const [error, setError] = useState<string>();
  const term = q.trim();
  const query = { q: term || undefined, pageSize: 8, sort: 'title' as const };
  const results = useQuery({ queryKey: qk.contractList(query), queryFn: () => api.getContracts(query) });
  const linked = new Set([contract.id, ...contract.links.map((l) => l.contractId)]);
  const options = (results.data?.items ?? []).filter((i) => !linked.has(i.id));

  const save = useMutation({
    mutationFn: () => api.createLink(contract.id, { toContractId: toId, kind }),
    onSuccess: async () => {
      await invalidate();
      toast.show('Documents linked');
      onClose();
    },
    onError: (e) => toast.error(e),
  });

  const submit = () => {
    if (!toId) return setError('Choose a document to link to');
    setError(undefined);
    save.mutate();
  };

  return (
    <Modal
      title="Link a document"
      subtitle={contract.title}
      onClose={onClose}
      onSubmit={submit}
      footer={
        <>
          <Button variant="secondary" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" icon="link" loading={save.isPending}>
            Link
          </Button>
        </>
      }
    >
      <Field label="Find a document" hint="Search by title, counterparty or contract number.">
        {(p) => (
          <TextInput
            {...p}
            type="search"
            value={q}
            onChange={(e) => {
              setQ(e.target.value);
              setToId('');
            }}
          />
        )}
      </Field>
      <fieldset style={{ border: 0, padding: 0, margin: 0 }}>
        <legend className="field__label" style={{ marginBottom: 6 }}>
          Document
        </legend>
        {results.isLoading ? (
          <Skeleton height={56} radius={12} />
        ) : options.length === 0 ? (
          <span className="secondary">{term ? `No other contracts match "${term}".` : 'No other documents to link to.'}</span>
        ) : (
          <div className="stack" style={{ gap: 8 }}>
            {options.map((o) => (
              <label key={o.id} className="choice" data-checked={toId === o.id || undefined}>
                <input type="radio" name="link-target" checked={toId === o.id} onChange={() => { setToId(o.id); setError(undefined); }} />
                <span className="choice__title">{o.title}</span>
                <span className="choice__text">
                  {o.counterparty} · {o.entityName} · {o.contractNo}
                </span>
              </label>
            ))}
          </div>
        )}
        {error ? (
          <span className="field__error" role="alert" style={{ display: 'block', marginTop: 8 }}>
            {error}
          </span>
        ) : null}
      </fieldset>
      <Field label="How are they related">{(p) => <Select {...p} value={kind} onChange={(e) => setKind(e.target.value as LinkKind)} options={LINK_KINDS} />}</Field>
    </Modal>
  );
}
