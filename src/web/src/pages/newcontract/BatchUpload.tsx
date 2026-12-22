import { useEffect, useMemo, useRef, useState, type DragEvent } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate, useParams } from 'react-router-dom';
import { ApiError } from '../../api/api';
import type { ExtractResult, RoleKind, UploadBatch } from '../../api/types';
import { permissions, useApi, useAppConfig, useInvalidateContracts, useLookups, useMe, useScope } from '../../app/context';
import { Button, ButtonLink, Card, CardTitle, EmptyState, Icon, Pill, Select, Skeleton, TextInput, useToast } from '../../components';
import { ContractForm } from '../../features/ContractForm';
import { counterpartyOf, groupProblems, orderFiles, proposeGroups, titleOf } from '../../lib/batch';
import { takeHandedOffFiles } from '../../lib/batchHandoff';
import { errorMessage } from '../../lib/errors';
import { fileExtension, formatFileSize, plural } from '../../lib/format';
import { formatDate } from '../../lib/dates';
import { acceptAllLabel, applySuggestions, suggestionNotes } from '../../lib/suggestions';
import { INTAKE_ACCEPT, intakeUploadError } from '../../lib/uploads';
import { draftToInput, emptyDraft, hasErrors, validateDraft, type ContractDraft, type DraftErrors } from '../../lib/validation';

/**
 * December 2026: multi-document upload. Several files are read (OCR for scans), sorted into
 * proposed records (main contract with its appendices and amendments, one record per agreement),
 * reviewed one record at a time, and created together in a final step. The working state is
 * saved on the upload batch, so the user can leave and come back within 14 days.
 */

const STAGES = ['Upload and sort', 'Review each record', 'Create all'] as const;
type Stage = 'sort' | 'review' | 'finalise';

const KIND_OPTIONS: { value: RoleKind; label: string }[] = [
  { value: 'Main', label: 'Main document' },
  { value: 'Appendix', label: 'Appendix' },
  { value: 'Amendment', label: 'Amendment' },
  { value: 'Other', label: 'Other' },
];
const KIND_LABEL: Record<RoleKind, string> = { Main: 'Main document', Appendix: 'Appendix', Amendment: 'Amendment', Other: 'Other' };

interface FileState {
  kind: RoleKind;
  number: string;
}

interface GroupResult {
  contractId: string;
  contractNo: string;
  submitted: boolean;
  warning: string | null;
}

interface GroupState {
  id: string;
  fileIds: string[];
  draft: ContractDraft | null;
  pending: string[];
  accepted: string[];
  reviewed: boolean;
  /** null = follow the choice for all records. */
  submit: boolean | null;
  result: GroupResult | null;
  error: string | null;
}

export interface BatchState {
  version: 1;
  stage: Stage;
  proposed: boolean;
  files: Record<string, FileState>;
  groups: GroupState[];
  unsorted: string[];
  submitAll: boolean;
  active: string | null;
}

const EMPTY_STATE: BatchState = { version: 1, stage: 'sort', proposed: false, files: {}, groups: [], unsorted: [], submitAll: false, active: null };

function readState(raw: Record<string, unknown> | undefined): BatchState {
  if (raw && raw.version === 1 && Array.isArray(raw.groups)) return { ...EMPTY_STATE, ...(raw as unknown as BatchState) };
  return EMPTY_STATE;
}

let groupCounter = 0;
const newGroupId = () => `g${Date.now().toString(36)}${(groupCounter++).toString(36)}`;

function newGroup(fileIds: string[]): GroupState {
  return { id: newGroupId(), fileIds, draft: null, pending: [], accepted: [], reviewed: false, submit: null, result: null, error: null };
}

interface UploadRow {
  key: string;
  name: string;
  status: 'waiting' | 'reading' | 'failed';
  error?: string;
}

export function BatchUpload() {
  const { id = '' } = useParams();
  const api = useApi();
  const me = useMe();
  const scope = useScope();
  const lookups = useLookups();
  const config = useAppConfig();
  const toast = useToast();
  const navigate = useNavigate();
  const client = useQueryClient();
  const invalidate = useInvalidateContracts();
  const rules = { customFields: config.customFields, fieldRules: config.fieldRules, enforceRequired: true, choices: { paymentTerms: (lookups.paymentTerms ?? []).map((t) => t.name), currencies: lookups.currencies } };

  const batch = useQuery({ queryKey: ['upload-batch', id], queryFn: () => api.getUploadBatch(id), enabled: !!id, staleTime: Infinity, retry: false });

  const [files, setFiles] = useState<ExtractResult[]>([]);
  const [state, setState] = useState<BatchState>(EMPTY_STATE);
  const [loaded, setLoaded] = useState(false);
  const [uploads, setUploads] = useState<UploadRow[]>([]);
  const [errors, setErrors] = useState<DraftErrors>({});
  const [tried, setTried] = useState(false);
  const [finished, setFinished] = useState<GroupState[] | null>(null);
  const [confirmDiscard, setConfirmDiscard] = useState(false);
  const addRef = useRef<HTMLInputElement>(null);
  const headingRef = useRef<HTMLHeadingElement>(null);

  // ----- load the batch once, then upload the handed-off files one by one -----
  useEffect(() => {
    if (!batch.data || loaded) return;
    const data: UploadBatch = batch.data;
    setFiles(data.files);
    setState(readState(data.state));
    setLoaded(true);
    const handed = takeHandedOffFiles(id);
    if (handed.length > 0) void uploadAll(handed, data.files.length, data.maxFiles);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [batch.data, loaded]);

  const maxFiles = batch.data?.maxFiles ?? 20;

  async function uploadAll(list: File[], already: number, max: number) {
    const rows: UploadRow[] = list.map((f, i) => ({ key: `${Date.now()}-${i}`, name: f.name, status: 'waiting' }));
    setUploads((u) => [...u, ...rows]);
    let count = already;
    for (let i = 0; i < list.length; i++) {
      const file = list[i]!;
      const row = rows[i]!;
      const fail = (error: string) => setUploads((u) => u.map((r) => (r.key === row.key ? { ...r, status: 'failed', error } : r)));
      const problem = intakeUploadError(file);
      if (problem) {
        fail(problem);
        continue;
      }
      if (count >= max) {
        fail(`An upload holds at most ${max} files. Start another upload for the rest.`);
        continue;
      }
      setUploads((u) => u.map((r) => (r.key === row.key ? { ...r, status: 'reading' } : r)));
      try {
        const result = await api.addUploadBatchFile(id, file);
        count++;
        setFiles((f) => [...f, result]);
        setUploads((u) => u.filter((r) => r.key !== row.key));
        setState((s) => (s.proposed ? { ...s, files: { ...s.files, [result.uploadId]: fileStateOf(result) }, unsorted: [...s.unsorted, result.uploadId] } : s));
      } catch (e) {
        fail(errorMessage(e, 'The file could not be read.'));
      }
    }
  }

  const reading = uploads.some((u) => u.status !== 'failed');

  // ----- propose groups when every file has been read -----
  useEffect(() => {
    if (!loaded || reading || state.proposed || files.length === 0) return;
    setState((s) => propose(s, files));
  }, [loaded, reading, state.proposed, files]);

  // ----- keep the working state on the server (debounced) -----
  const saveTimer = useRef<number | undefined>(undefined);
  useEffect(() => {
    if (!loaded || finished) return;
    window.clearTimeout(saveTimer.current);
    saveTimer.current = window.setTimeout(() => {
      api.saveUploadBatchState(id, state as unknown as Record<string, unknown>).catch(() => undefined);
    }, 600);
    return () => window.clearTimeout(saveTimer.current);
  }, [state, loaded, finished, api, id]);

  const byId = useMemo(() => new Map(files.map((f) => [f.uploadId, f])), [files]);
  const groups = state.groups;
  const problemsOf = (g: GroupState) => groupProblems(g.fileIds, state.files);
  const sortBlocked = reading || state.unsorted.length > 0 || groups.length === 0 || groups.some((g) => problemsOf(g).length > 0);

  const setStage = (stage: Stage) => {
    setState((s) => ({ ...s, stage, active: stage === 'review' ? (s.active ?? s.groups.find((g) => !g.reviewed)?.id ?? s.groups[0]?.id ?? null) : s.active }));
    window.scrollTo(0, 0);
    window.setTimeout(() => headingRef.current?.focus({ preventScroll: true }), 0);
  };

  // ----- sorting -----
  const moveFile = (fileId: string, target: string) => {
    setState((s) => {
      const groupsWithout = s.groups.map((g) => ({ ...g, fileIds: g.fileIds.filter((x) => x !== fileId), reviewed: g.fileIds.includes(fileId) ? false : g.reviewed }));
      const unsorted = s.unsorted.filter((x) => x !== fileId);
      let next: GroupState[];
      if (target === 'new') next = [...groupsWithout, newGroup([fileId])];
      else if (target === 'unsorted') next = groupsWithout;
      else next = groupsWithout.map((g) => (g.id === target ? { ...g, fileIds: orderFiles([...g.fileIds, fileId], s.files), draft: g.draft, reviewed: false } : g));
      return { ...s, groups: next.filter((g) => g.fileIds.length > 0 || g.result), unsorted: target === 'unsorted' ? [...unsorted, fileId] : unsorted };
    });
  };

  const setFileState = (fileId: string, patch: Partial<FileState>) =>
    setState((s) => ({
      ...s,
      files: { ...s.files, [fileId]: { ...(s.files[fileId] ?? { kind: 'Main', number: '' }), ...patch } },
      // A new main document changes what the record is: its details are read again.
      groups: s.groups.map((g) => (g.fileIds.includes(fileId) ? { ...g, fileIds: orderFiles(g.fileIds, { ...s.files, [fileId]: { ...(s.files[fileId] ?? { kind: 'Main', number: '' }), ...patch } }), reviewed: false, draft: patch.kind === 'Main' ? null : g.draft } : g)),
    }));

  const remove = useMutation({
    mutationFn: (fileId: string) => api.removeUploadBatchFile(id, fileId),
    onSuccess: (_, fileId) => {
      setFiles((f) => f.filter((x) => x.uploadId !== fileId));
      setState((s) => ({ ...s, groups: s.groups.map((g) => ({ ...g, fileIds: g.fileIds.filter((x) => x !== fileId) })).filter((g) => g.fileIds.length > 0), unsorted: s.unsorted.filter((x) => x !== fileId) }));
    },
    onError: (e) => toast.error(e, 'The file could not be removed. Try again.'),
  });

  const [dragging, setDragging] = useState<string | null>(null);
  const [over, setOver] = useState<string | null>(null);
  const dropOn = (target: string) => ({
    onDragOver: (e: DragEvent) => {
      if (!dragging) return;
      e.preventDefault();
      setOver(target);
    },
    onDragLeave: () => setOver((o) => (o === target ? null : o)),
    onDrop: (e: DragEvent) => {
      e.preventDefault();
      setOver(null);
      if (dragging) moveFile(dragging, target);
      setDragging(null);
    },
  });

  const addFiles = (list: FileList | null) => {
    const picked = list ? Array.from(list) : [];
    if (picked.length > 0) void uploadAll(picked, files.length, maxFiles);
  };

  // ----- review -----
  const active = groups.find((g) => g.id === state.active) ?? groups[0];
  const mainOf = (g: GroupState) => byId.get(g.fileIds.find((x) => state.files[x]?.kind === 'Main') ?? g.fileIds[0] ?? '');

  /** The record's details, first read from the main document's suggestions. */
  const draftOf = (g: GroupState): { draft: ContractDraft; pending: string[]; accepted: string[] } => {
    if (g.draft) return { draft: g.draft, pending: g.pending, accepted: g.accepted };
    const base = emptyDraft({ ownerId: me.id, entityId: scope.entityId || (me.managedEntityIds[0] ?? ''), departmentId: me.departmentIds.length === 1 ? (me.departmentIds[0] ?? '') : '' });
    const main = mainOf(g);
    if (!main) return { draft: base, pending: [], accepted: [] };
    const applied = applySuggestions(base, main.suggestions, lookups);
    const draft = !applied.draft.summary && main.summary ? { ...applied.draft, summary: main.summary } : applied.draft;
    return { draft, pending: applied.fields, accepted: [] };
  };

  // Match a suggested counterparty to the master data (exact name), as on a single upload.
  useEffect(() => {
    if (state.stage !== 'review' || !active || active.draft) return;
    const initial = draftOf(active);
    setState((s) => ({ ...s, groups: s.groups.map((g) => (g.id === active.id ? { ...g, ...initial } : g)) }));
    const name = initial.draft.counterpartyName.trim();
    if (!initial.draft.supplierId && name) {
      void api
        .getCounterparties(name)
        .then((list) => {
          const hit = list.find((c) => c.isActive && c.name.trim().toLowerCase() === name.toLowerCase());
          if (!hit) return;
          setState((s) => ({
            ...s,
            groups: s.groups.map((g) => (g.id === active.id && g.draft && !g.draft.supplierId && g.draft.counterpartyName.trim().toLowerCase() === name.toLowerCase() ? { ...g, draft: { ...g.draft, supplierId: hit.id, counterpartyName: hit.name } } : g)),
          }));
        })
        .catch(() => undefined);
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [state.stage, active?.id, active?.draft]);

  const patchActive = (patch: Partial<ContractDraft>) => {
    if (!active?.draft) return;
    const draft = { ...active.draft, ...patch };
    const pending = active.pending.filter((f) => !(f in patch));
    setState((s) => ({ ...s, groups: s.groups.map((g) => (g.id === active.id ? { ...g, draft, pending, reviewed: false } : g)) }));
    if (tried) setErrors(validateDraft(draft, pending, rules));
  };

  const activeNotes = active ? suggestionNotes(mainOf(active)?.suggestions) : {};
  const activeAcceptable = active ? active.pending.filter((f) => !activeNotes[f]) : [];

  const acceptActive = (fields: string[]) => {
    if (!active?.draft) return;
    const pending = active.pending.filter((f) => !fields.includes(f));
    const accepted = [...new Set([...active.accepted, ...fields.filter((f) => active.pending.includes(f))])];
    setState((s) => ({ ...s, groups: s.groups.map((g) => (g.id === active.id ? { ...g, pending, accepted } : g)) }));
    if (tried) setErrors(validateDraft(active.draft, pending, rules));
  };

  const selectGroup = (groupId: string) => {
    setErrors({});
    setTried(false);
    setState((s) => ({ ...s, active: groupId }));
    window.scrollTo(0, 0);
  };

  const markReviewed = () => {
    if (!active?.draft) return;
    setTried(true);
    const found = validateDraft(active.draft, active.pending, rules);
    setErrors(found);
    if (hasErrors(found)) {
      const n = Object.keys(found).length;
      toast.error(null, `${n === 1 ? 'One field needs' : `${n} fields need`} your attention before this record is reviewed.`);
      window.setTimeout(() => document.querySelector<HTMLElement>('.flow [aria-invalid="true"]')?.focus(), 0);
      return;
    }
    const nextGroup = groups.find((g) => g.id !== active.id && !g.reviewed);
    setState((s) => ({ ...s, groups: s.groups.map((g) => (g.id === active.id ? { ...g, reviewed: true } : g)), active: nextGroup?.id ?? s.active }));
    setTried(false);
    if (nextGroup) {
      toast.show('Record reviewed. Next record.');
      window.scrollTo(0, 0);
    } else setStage('finalise');
  };

  const allReviewed = groups.length > 0 && groups.every((g) => g.reviewed && g.draft);

  // ----- finalise -----
  const finalise = useMutation({
    mutationFn: async () => {
      let current = state;
      const commit = (next: BatchState) => {
        current = next;
        setState(next);
      };
      for (const g of current.groups) {
        if (g.result || !g.draft) continue;
        const main = g.fileIds.find((x) => current.files[x]?.kind === 'Main') ?? null;
        const attached = g.fileIds.filter((x) => x !== main).map((x) => ({ uploadId: x, kind: current.files[x]?.kind ?? 'Other', number: current.files[x]?.number || null }));
        const submit = g.submit ?? current.submitAll;
        try {
          let contract = await api.createContract({ ...draftToInput(g.draft), uploadId: main, attachedUploads: attached });
          let warning: string | null = null;
          if (submit) {
            try {
              contract = await api.submitContract(contract.id);
            } catch (e) {
              warning = `Saved as a draft. Submit for approval failed: ${errorMessage(e, 'unknown error').replace(/\.$/, '')}`;
            }
          }
          const result: GroupResult = { contractId: contract.id, contractNo: contract.contractNo, submitted: submit && !warning, warning };
          commit({ ...current, groups: current.groups.map((x) => (x.id === g.id ? { ...x, result, error: null } : x)) });
        } catch (e) {
          const message = e instanceof ApiError && e.problem.errors ? Object.values(e.problem.errors).flat().join(' ') || errorMessage(e) : errorMessage(e, 'The record could not be created.');
          commit({ ...current, groups: current.groups.map((x) => (x.id === g.id ? { ...x, error: message } : x)) });
        }
      }
      return current;
    },
    onSuccess: async (done) => {
      await invalidate();
      const failed = done.groups.filter((g) => !g.result);
      if (failed.length === 0) {
        setFinished(done.groups);
        try {
          await api.deleteUploadBatch(id);
        } catch {
          // The files are all used; an empty batch is removed by the clean-up job.
        }
        client.removeQueries({ queryKey: ['upload-batch', id] });
        client.removeQueries({ queryKey: ['upload-batches'] });
        toast.show(`${plural(done.groups.length, 'record')} created`);
      } else {
        toast.error(null, `${plural(failed.length, 'record')} could not be created. The reason is shown on each. Fix it and try again.`);
      }
    },
  });

  const discard = useMutation({
    mutationFn: () => api.deleteUploadBatch(id),
    onSuccess: () => {
      client.removeQueries({ queryKey: ['upload-batches'] });
      toast.show('Upload discarded');
      navigate('/contracts/new', { replace: true });
    },
    onError: (e) => toast.error(e, 'The upload could not be discarded. Try again.'),
  });

  // ----- render -----
  if (!permissions(me).canCreate) {
    return (
      <div className="center-page">
        <Card className="center-card">
          <EmptyState icon="doc" title="You cannot create documents" text="Your role is reader or approver." action={<ButtonLink to="/contracts" variant="secondary" size="md">Back to documents</ButtonLink>} />
        </Card>
      </div>
    );
  }

  if (finished) return <Finished groups={finished} files={state.files} byId={byId} />;

  if (batch.isError) {
    return (
      <div className="center-page">
        <Card className="center-card">
          <EmptyState icon="doc" title="Upload not found" text="It may have been finished, discarded, or removed after 14 days without changes." action={<ButtonLink to="/contracts/new" variant="secondary" size="md">New document</ButtonLink>} />
        </Card>
      </div>
    );
  }

  if (!loaded) {
    return (
      <div className="flow">
        <div className="flow__body">
          <div className="flow__main">
            <Skeleton height={36} width={280} />
            <Skeleton height={220} />
          </div>
        </div>
      </div>
    );
  }

  const stageIndex = state.stage === 'sort' ? 0 : state.stage === 'review' ? 1 : 2;
  const expires = batch.data?.expiresAt ? formatDate(batch.data.expiresAt.slice(0, 10)) : null;

  const fileRow = (fileId: string, groupId: string | null) => {
    const f = byId.get(fileId);
    if (!f) return null;
    const fs = state.files[fileId] ?? fileStateOf(f);
    const moveOptions = [
      ...groups.filter((g) => g.id !== groupId).map((g) => ({ value: g.id, label: `Record ${groups.indexOf(g) + 1}: ${groupName(g)}` })),
      { value: 'new', label: 'A new record' },
      ...(groupId ? [{ value: 'unsorted', label: 'Unsorted' }] : []),
    ];
    return (
      <li key={fileId} className="batch-file" draggable onDragStart={() => setDragging(fileId)} onDragEnd={() => setDragging(null)} data-dragging={dragging === fileId}>
        <span className="batch-file__grip" aria-hidden="true" title="Drag to another record">
          ⠿
        </span>
        <span className={`tile ${fileExtension(f.fileName) === 'PDF' ? 'tone-red' : 'tone-blue'}`} aria-hidden="true">
          {fileExtension(f.fileName).slice(0, 3)}
        </span>
        <div className="batch-file__text">
          <span className="batch-file__name">{f.fileName}</span>
          <span className="caption">
            {formatFileSize(f.size)}
            {f.pages ? ` · ${plural(f.pages, 'page')}` : ''}
            {counterpartyOf(f) ? ` · ${counterpartyOf(f)}` : ' · counterparty not found'}
          </span>
          {f.role?.reason ? <span className="caption">{f.role.reason}</span> : null}
          <span className="row-flex" style={{ gap: 6 }}>
            {f.ocr ? <Pill small tone="blue">Read from a scan (OCR)</Pill> : null}
            {f.role && f.role.confidence < 0.6 ? <Pill small tone="amber">Not sure what this is</Pill> : null}
            {f.note && !f.ocr ? <span className="file-card__note">{f.note}</span> : null}
          </span>
          {f.duplicate ? (
            <span className="batch-file__warn" role="note">
              Already stored as {f.duplicate.documentName} on <Link to={`/contracts/${f.duplicate.contractId}`}>{f.duplicate.contractNo} {f.duplicate.title}</Link>. Remove it here unless you want a second copy.
            </span>
          ) : null}
        </div>
        <div className="batch-file__controls">
          <div className="batch-file__role">
            <Select aria-label={`What ${f.fileName} is`} options={KIND_OPTIONS} value={fs.kind} onChange={(e) => setFileState(fileId, { kind: e.target.value as RoleKind })} />
            {fs.kind === 'Appendix' || fs.kind === 'Amendment' ? <TextInput aria-label={`${KIND_LABEL[fs.kind]} number of ${f.fileName}`} placeholder="No." value={fs.number} onChange={(e) => setFileState(fileId, { number: e.target.value })} /> : null}
          </div>
          <Select aria-label={`Move ${f.fileName} to`} options={moveOptions} placeholder="Move to…" value="" onChange={(e) => e.target.value && moveFile(fileId, e.target.value)} />
          <Button variant="secondary" size="md" iconOnly icon="trash" aria-label={`Remove ${f.fileName}`} loading={remove.isPending && remove.variables === fileId} onClick={() => remove.mutate(fileId)} />
        </div>
      </li>
    );
  };

  function groupName(g: GroupState): string {
    const main = mainOf(g);
    const party = g.draft?.counterpartyName || (main ? counterpartyOf(main) : '');
    const title = g.draft?.title || (main ? titleOf(main) : '');
    return [party || 'Unknown counterparty', title].filter(Boolean).join(' · ');
  }

  return (
    <div className="flow">
      <header className="flow__bar">
        <Link to="/contracts" style={{ fontSize: 14, fontWeight: 600 }}>
          Save and close
        </Link>
        <ol className="steps" aria-label="Steps">
          {STAGES.map((label, i) => {
            const st = i === stageIndex ? 'on' : i < stageIndex ? 'done' : 'todo';
            const inner = (
              <>
                <span className="step__n" aria-hidden="true">
                  {st === 'done' ? <Icon name="check" size={12} stroke={3} /> : i + 1}
                </span>
                <span className="step__label">{label}</span>
              </>
            );
            return (
              <li key={label} aria-current={st === 'on' ? 'step' : undefined}>
                {st === 'done' ? (
                  <button type="button" className="step step--done" disabled={finalise.isPending} onClick={() => setStage(i === 0 ? 'sort' : 'review')}>
                    {inner}
                  </button>
                ) : (
                  <span className={`step${st === 'on' ? ' step--on' : ''}`}>{inner}</span>
                )}
              </li>
            );
          })}
        </ol>
        {confirmDiscard ? (
          <Button variant="secondary" size="md" loading={discard.isPending} onClick={() => discard.mutate()} onBlur={() => setConfirmDiscard(false)}>
            Click again to discard
          </Button>
        ) : (
          <Button variant="secondary" size="md" disabled={finalise.isPending || groups.some((g) => g.result)} onClick={() => setConfirmDiscard(true)}>
            Discard upload
          </Button>
        )}
      </header>

      <main className="flow__body">
        {state.stage === 'sort' ? (
          <div className="flow__main" style={{ flexBasis: '100%' }}>
            <div className="stack" style={{ gap: 6 }}>
              <h1 className="h1" style={{ fontSize: 28 }} tabIndex={-1} ref={headingRef}>
                Upload several documents
              </h1>
              <span className="page-sub">
                We read each file, suggest what it is and group the files into records: a main contract with its appendices and amendments. Check the groups, then review each record. Nothing is saved as a record until the last step.
                {expires ? ` This upload is kept until ${expires}.` : ''}
              </span>
            </div>

            {uploads.length > 0 ? (
              <Card pad className="stack" style={{ gap: 8 }} aria-label="Files being read">
                <CardTitle>{reading ? `Reading ${plural(uploads.filter((u) => u.status !== 'failed').length, 'file')}…` : 'Files that could not be read'}</CardTitle>
                <ul className="batch-uploads" role="status">
                  {uploads.map((u) => (
                    <li key={u.key}>
                      <span style={{ fontWeight: 600 }}>{u.name}</span>{' '}
                      <span className={u.status === 'failed' ? 'batch-file__warn' : 'caption'}>{u.status === 'reading' ? 'Reading, scans take a little longer…' : u.status === 'waiting' ? 'Waiting' : u.error}</span>
                    </li>
                  ))}
                </ul>
                {!reading ? (
                  <Button variant="secondary" size="md" style={{ alignSelf: 'flex-start' }} onClick={() => setUploads([])}>
                    Dismiss
                  </Button>
                ) : null}
              </Card>
            ) : null}

            {state.unsorted.length > 0 ? (
              <Card pad className={`stack batch-group batch-group--unsorted${over === 'unsorted' ? ' batch-group--over' : ''}`} style={{ gap: 10 }} aria-labelledby="unsorted-h" {...dropOn('unsorted')}>
                <CardTitle id="unsorted-h">Unsorted ({state.unsorted.length})</CardTitle>
                <span className="caption">We could not tell where these belong. Move each to a record, start a new record, or remove it.</span>
                <ul className="batch-files">{state.unsorted.map((x) => fileRow(x, null))}</ul>
              </Card>
            ) : null}

            {groups.map((g, i) => {
              const problems = problemsOf(g);
              return (
                <Card key={g.id} pad className={`stack batch-group${over === g.id ? ' batch-group--over' : ''}`} style={{ gap: 10 }} aria-labelledby={`${g.id}-h`} {...dropOn(g.id)}>
                  <div className="row-flex" style={{ justifyContent: 'space-between', gap: 8 }}>
                    <CardTitle id={`${g.id}-h`}>
                      Record {i + 1}: {groupName(g)}
                    </CardTitle>
                    <span className="caption">{plural(g.fileIds.length, 'file')}</span>
                  </div>
                  {problems.map((p) => (
                    <span key={p} className="batch-file__warn" role="note">
                      {p}
                    </span>
                  ))}
                  <ul className="batch-files">{g.fileIds.map((x) => fileRow(x, g.id))}</ul>
                </Card>
              );
            })}

            {loaded && files.length === 0 && !reading ? <EmptyState icon="upload" title="No files yet" text="Add the contract files: main contracts, appendices and amendments, for one or more counterparties." /> : null}

            <div className="row-flex" style={{ justifyContent: 'space-between', gap: 12, flexWrap: 'wrap' }}>
              <div className="row-flex" style={{ gap: 8 }}>
                <input
                  ref={addRef}
                  type="file"
                  multiple
                  className="sr-only"
                  tabIndex={-1}
                  aria-hidden="true"
                  accept={INTAKE_ACCEPT}
                  onChange={(e) => {
                    addFiles(e.target.files);
                    e.target.value = '';
                  }}
                />
                <Button variant="secondary" size="md" icon="upload" disabled={files.length + uploads.length >= maxFiles} onClick={() => addRef.current?.click()}>
                  Add files
                </Button>
                {files.length > 1 ? (
                  <Button variant="tint" size="md" disabled={reading} onClick={() => setState((s) => propose({ ...s, proposed: false }, files))}>
                    Sort again
                  </Button>
                ) : null}
                <span className="caption" style={{ alignSelf: 'center' }}>
                  {files.length} of {maxFiles} files
                </span>
              </div>
              <Button size="md" disabled={sortBlocked} onClick={() => setStage('review')}>
                Review {plural(groups.length, 'record')}
              </Button>
            </div>
            {!reading && sortBlocked && files.length > 0 ? <span className="caption" style={{ textAlign: 'right' }}>{state.unsorted.length > 0 ? 'Place or remove the unsorted files first.' : 'Fix the records marked above first.'}</span> : null}
          </div>
        ) : null}

        {state.stage === 'review' && active ? (
          <>
            <nav className="batch-nav" aria-label="Records">
              {groups.map((g, i) => (
                <button key={g.id} type="button" className={`batch-nav__item${g.id === active.id ? ' batch-nav__item--on' : ''}`} aria-current={g.id === active.id ? 'true' : undefined} onClick={() => selectGroup(g.id)}>
                  <span className="batch-nav__n">{g.reviewed ? <Icon name="check" size={12} stroke={3} /> : i + 1}</span>
                  <span className="batch-nav__text">
                    <span className="batch-nav__title">{groupName(g)}</span>
                    <span className="caption">{g.reviewed ? 'Reviewed' : 'To review'} · {plural(g.fileIds.length, 'file')}</span>
                  </span>
                </button>
              ))}
            </nav>
            <div className="flow__main">
              <div className="stack" style={{ gap: 6 }}>
                <h1 className="h1" style={{ fontSize: 28 }} tabIndex={-1} ref={headingRef}>
                  Record {groups.indexOf(active) + 1} of {groups.length}
                </h1>
                <span className="page-sub">We filled in what we could from the main document. Check each suggestion.</span>
              </div>
              <Card pad className="stack" style={{ gap: 8 }} aria-label="Files in this record">
                <CardTitle>Files in this record</CardTitle>
                <ul className="batch-summary">
                  {active.fileIds.map((x) => {
                    const f = byId.get(x);
                    const fs = state.files[x];
                    return f ? (
                      <li key={x}>
                        <Pill small tone={fs?.kind === 'Main' ? 'green' : 'gray'}>
                          {KIND_LABEL[fs?.kind ?? 'Other']}
                          {fs?.number ? ` ${fs.number}` : ''}
                        </Pill>{' '}
                        {f.fileName}
                        {f.ocr ? <span className="caption"> · read from a scan</span> : null}
                      </li>
                    ) : null;
                  })}
                </ul>
                <div className="row-flex" style={{ gap: 8 }}>
                  <Button variant="secondary" size="md" onClick={() => setStage('sort')}>
                    Change files
                  </Button>
                  <Button variant="tint" size="md" disabled={!active.draft || activeAcceptable.length === 0} onClick={() => acceptActive(activeAcceptable)}>
                    {acceptAllLabel(active.pending.length, activeAcceptable.length)}
                  </Button>
                </div>
              </Card>
              {tried && hasErrors(errors) ? (
                <p className="error-summary" role="alert">
                  {Object.keys(errors).length === 1 ? 'One field needs' : `${Object.keys(errors).length} fields need`} your attention. Marked in red below.
                </p>
              ) : null}
              {active.draft ? (
                <Card>
                  <ContractForm key={active.id} applyTypeDefaults showTags draft={active.draft} errors={errors} onPatch={patchActive} suggestions={{ pending: new Set(active.pending), accepted: new Set(active.accepted), notes: activeNotes, onAccept: (f) => acceptActive([f]) }} />
                </Card>
              ) : (
                <Skeleton height={320} />
              )}
              <div className="row-flex" style={{ justifyContent: 'flex-end', gap: 8 }}>
                {allReviewed ? (
                  <Button variant="secondary" onClick={() => setStage('finalise')}>
                    Go to the last step
                  </Button>
                ) : null}
                <Button onClick={markReviewed} disabled={!active.draft}>
                  {groups.filter((g) => !g.reviewed && g.id !== active.id).length > 0 ? 'Reviewed, next record' : 'Reviewed, go to the last step'}
                </Button>
              </div>
            </div>
          </>
        ) : null}

        {state.stage === 'finalise' ? (
          <div className="flow__main" style={{ flexBasis: '100%' }}>
            <div className="stack" style={{ gap: 6 }}>
              <h1 className="h1" style={{ fontSize: 28 }} tabIndex={-1} ref={headingRef}>
                Create {plural(groups.length, 'record')}
              </h1>
              <span className="page-sub">Each record is saved with its files and follows its own approval route. A record that fails stays here with the reason; the others are still created.</span>
            </div>
            <Card pad>
              <div className="row-flex" style={{ gap: 12, flexWrap: 'wrap', alignItems: 'center' }}>
              <label htmlFor="submit-all" style={{ fontWeight: 600 }}>
                For all records
              </label>
              <Select
                id="submit-all"
                style={{ width: 'auto', minWidth: 220 }}
                options={[
                  { value: 'draft', label: 'Save as drafts' },
                  { value: 'submit', label: 'Submit for approval' },
                ]}
                value={state.submitAll ? 'submit' : 'draft'}
                onChange={(e) => setState((s) => ({ ...s, submitAll: e.target.value === 'submit' }))}
              />
              <span className="caption">You can change it for one record below.</span>
              </div>
            </Card>
            <Card clip>
              <table className="table batch-table">
                <thead>
                  <tr>
                    <th scope="col">Record</th>
                    <th scope="col">Files</th>
                    <th scope="col">Owner</th>
                    <th scope="col">Save as</th>
                    <th scope="col">Status</th>
                  </tr>
                </thead>
                <tbody>
                  {groups.map((g, i) => {
                    const owner = lookups.users.find((u) => u.id === g.draft?.ownerId)?.name ?? '–';
                    const submit = g.submit ?? state.submitAll;
                    return (
                      <tr key={g.id}>
                        <td>
                          <span style={{ fontWeight: 600 }}>
                            {i + 1}. {g.draft?.title || groupName(g)}
                          </span>
                          <br />
                          <span className="caption">{g.draft?.counterpartyName || 'No counterparty'}</span>
                        </td>
                        <td>
                          {g.fileIds.map((x) => (
                            <span key={x} className="caption" style={{ display: 'block' }}>
                              {KIND_LABEL[state.files[x]?.kind ?? 'Other']}
                              {state.files[x]?.number ? ` ${state.files[x]?.number}` : ''}: {byId.get(x)?.fileName}
                            </span>
                          ))}
                        </td>
                        <td>{owner}</td>
                        <td>
                          {g.result ? (
                            g.result.submitted ? 'Submitted' : 'Draft'
                          ) : (
                            <Select
                              aria-label={`Save record ${i + 1} as`}
                              options={[
                                { value: 'draft', label: 'Draft' },
                                { value: 'submit', label: 'Submit for approval' },
                              ]}
                              value={submit ? 'submit' : 'draft'}
                              onChange={(e) => setState((s) => ({ ...s, groups: s.groups.map((x) => (x.id === g.id ? { ...x, submit: e.target.value === 'submit' } : x)) }))}
                            />
                          )}
                        </td>
                        <td>
                          {g.result ? (
                            <span>
                              <Pill small tone="green">
                                Created
                              </Pill>{' '}
                              <Link to={`/contracts/${g.result.contractId}`}>{g.result.contractNo}</Link>
                              {g.result.warning ? <span className="batch-file__warn" style={{ display: 'block' }}>{g.result.warning}</span> : null}
                            </span>
                          ) : g.error ? (
                            <span className="batch-file__warn" role="alert">
                              {g.error}{' '}
                              <button type="button" className="link-btn" onClick={() => selectGroupForFix(g.id)}>
                                Fix
                              </button>
                            </span>
                          ) : !g.reviewed ? (
                            <Pill small tone="amber">
                              Not reviewed
                            </Pill>
                          ) : (
                            <span className="caption">Ready</span>
                          )}
                        </td>
                      </tr>
                    );
                  })}
                </tbody>
              </table>
            </Card>
            <div className="row-flex" style={{ justifyContent: 'space-between', gap: 8 }}>
              <Button variant="secondary" disabled={finalise.isPending} onClick={() => setStage('review')}>
                Back to review
              </Button>
              <Button loading={finalise.isPending} disabled={!allReviewed} onClick={() => finalise.mutate()}>
                {groups.some((g) => g.result) ? 'Try the remaining records again' : `Create ${plural(groups.length, 'record')}`}
              </Button>
            </div>
            {!allReviewed ? <span className="caption" style={{ textAlign: 'right' }}>Review every record first.</span> : null}
          </div>
        ) : null}
      </main>
    </div>
  );

  function selectGroupForFix(groupId: string) {
    setState((s) => ({ ...s, stage: 'review', active: groupId, groups: s.groups.map((g) => (g.id === groupId ? { ...g, reviewed: false } : g)) }));
    window.scrollTo(0, 0);
  }
}

function fileStateOf(f: ExtractResult): FileState {
  return { kind: f.role?.kind ?? 'Main', number: f.role?.number ?? '' };
}

function propose(s: BatchState, files: ExtractResult[]): BatchState {
  const proposal = proposeGroups(files);
  const fileStates: Record<string, FileState> = {};
  for (const f of files) fileStates[f.uploadId] = s.files[f.uploadId] ?? fileStateOf(f);
  // Already created records stay as they are.
  const kept = s.groups.filter((g) => g.result);
  const used = new Set(kept.flatMap((g) => g.fileIds));
  const groups = proposal.groups.map((g) => g.fileIds.filter((x) => !used.has(x))).filter((ids) => ids.length > 0).map((ids) => newGroup(orderFiles(ids, fileStates)));
  return { ...s, proposed: true, files: fileStates, groups: [...kept, ...groups], unsorted: proposal.unsorted.filter((x) => !used.has(x)), active: null };
}

function Finished({ groups, files, byId }: { groups: GroupState[]; files: Record<string, FileState>; byId: Map<string, ExtractResult> }) {
  return (
    <div className="center-page">
      <Card pad className="center-card stack" style={{ gap: 14, maxWidth: 640 }}>
        <h1 className="h1" style={{ fontSize: 26 }}>
          {plural(groups.length, 'record')} created
        </h1>
        <ul className="batch-summary">
          {groups.map((g) => (
            <li key={g.id}>
              {g.result ? <Link to={`/contracts/${g.result.contractId}`}>{g.result.contractNo}</Link> : null} {g.draft?.title} · {g.draft?.counterpartyName} ·{' '}
              <span className="caption">
                {plural(g.fileIds.length, 'file')}, {g.result?.submitted ? 'submitted for approval' : 'saved as a draft'}
                {g.fileIds.some((x) => byId.get(x)?.ocr) ? ', text read from scans' : ''}
                {g.fileIds.filter((x) => files[x]?.kind !== 'Main').length > 0 ? `, ${plural(g.fileIds.filter((x) => files[x]?.kind !== 'Main').length, 'appendix or amendment', 'appendices or amendments')}` : ''}
              </span>
              {g.result?.warning ? <span className="batch-file__warn" style={{ display: 'block' }}>{g.result.warning}</span> : null}
            </li>
          ))}
        </ul>
        <div className="row-flex" style={{ gap: 8 }}>
          <ButtonLink to="/contracts" size="md">
            Go to documents
          </ButtonLink>
          <ButtonLink to="/contracts/new" variant="secondary" size="md">
            Upload more
          </ButtonLink>
        </div>
      </Card>
    </div>
  );
}
