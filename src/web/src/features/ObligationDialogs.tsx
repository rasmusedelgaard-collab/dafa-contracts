import { useState } from 'react';
import { useMutation, useQuery } from '@tanstack/react-query';
import { useApi, useInvalidateContracts } from '../app/context';
import { Button, EmptyState, ErrorState, Field, Modal, SkeletonRows, Textarea, useToast } from '../components';
import { formatDate, formatDateTime } from '../lib/dates';
import { plural } from '../lib/format';
import { PersonField } from './Pickers';

const NOTE_MAX = 1000;

/** Query key of a task or obligation's completion history (under `contracts`, so contract changes refresh it). */
const historyKey = (id: string) => ['contracts', 'obligation-history', id] as const;

/**
 * December 2026: "Mark done" asks for an optional note, kept in the completion history.
 * One id completes one item; several ids complete them all or none.
 */
export function CompleteObligationDialog({ ids, title, onClose, onDone }: { ids: string[]; title: string; onClose: () => void; onDone?: () => void }) {
  const api = useApi();
  const toast = useToast();
  const invalidate = useInvalidateContracts();
  const [note, setNote] = useState('');
  const single = ids.length === 1;
  const save = useMutation({
    mutationFn: async () => {
      if (single) {
        const o = await api.completeObligation(ids[0]!, note.trim() || null);
        return o.status === 'Done' ? 'Marked as done' : `Marked as done. Next due ${formatDate(o.dueDate)}`;
      }
      const r = await api.completeObligations(ids, note.trim() || null);
      return `${plural(r.updated, 'item')} marked as done`;
    },
    onSuccess: async (message) => {
      await invalidate();
      toast.show(message);
      onDone?.();
      onClose();
    },
    onError: (e) => toast.error(e),
  });
  return (
    <Modal
      title={single ? 'Mark as done' : `Mark ${ids.length} as done`}
      subtitle={title}
      onClose={onClose}
      onSubmit={() => save.mutate()}
      footer={
        <>
          <Button variant="secondary" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" icon="check" loading={save.isPending}>
            Mark done
          </Button>
        </>
      }
    >
      <Field label="Note" optional hint="Kept in the history, for example what was sent and to whom." error={note.length > NOTE_MAX ? `At most ${NOTE_MAX} characters` : undefined}>
        {(p) => <Textarea {...p} data-autofocus rows={3} maxLength={NOTE_MAX} value={note} onChange={(e) => setNote(e.target.value)} placeholder="For example: Report sent to the supplier's account manager" />}
      </Field>
    </Modal>
  );
}

/** December 2026: who marked each period done, when, and their note. */
export function ObligationHistoryDialog({ id, title, onClose }: { id: string; title: string; onClose: () => void }) {
  const api = useApi();
  const history = useQuery({ queryKey: historyKey(id), queryFn: () => api.getObligationHistory(id) });
  return (
    <Modal
      title="History"
      subtitle={title}
      onClose={onClose}
      footer={
        <Button variant="secondary" onClick={onClose}>
          Close
        </Button>
      }
    >
      {history.isLoading ? (
        <SkeletonRows rows={3} label="Loading history" />
      ) : history.isError ? (
        <ErrorState text="The history could not be loaded." onRetry={() => void history.refetch()} />
      ) : !history.data?.length ? (
        <EmptyState compact icon="clock" title="Not done yet" text="Each time it is marked as done, it shows up here." />
      ) : (
        <ul className="stack" style={{ gap: 10 }}>
          {history.data.map((h) => (
            <li key={h.id} className="wide-row">
              <div className="wide-row__main">
                <span className="wide-row__a">
                  {formatDateTime(h.completedAt)} · {h.completedByName}
                </span>
                <span className="caption">{h.dueDate ? `Due ${formatDate(h.dueDate)}` : 'No due date'}</span>
                {h.note ? <span className="caption" style={{ color: 'var(--text-1)' }}>{h.note}</span> : null}
              </div>
            </li>
          ))}
        </ul>
      )}
    </Modal>
  );
}

/** December 2026: change the responsible person of several items (administrators and document owners). */
export function ReassignObligationsDialog({ ids, onClose, onDone }: { ids: string[]; onClose: () => void; onDone?: () => void }) {
  const api = useApi();
  const toast = useToast();
  const invalidate = useInvalidateContracts();
  const [to, setTo] = useState<string | null>(null);
  const [error, setError] = useState<string | undefined>();
  const save = useMutation({
    mutationFn: () => api.reassignObligations(ids, to!),
    onSuccess: async (r) => {
      await invalidate();
      toast.show(r.updated === 0 ? 'Nothing changed' : `Responsible person changed on ${plural(r.updated, 'item')}`);
      onDone?.();
      onClose();
    },
    onError: (e) => toast.error(e),
  });
  return (
    <Modal
      title="Change responsible person"
      subtitle={plural(ids.length, 'task or obligation', 'tasks and obligations')}
      onClose={onClose}
      onSubmit={() => {
        if (!to) setError('Choose who takes over');
        else save.mutate();
      }}
      footer={
        <>
          <Button variant="secondary" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" loading={save.isPending}>
            Change
          </Button>
        </>
      }
    >
      <PersonField label="New responsible person" value={to} onChange={(v) => { setTo(v); setError(undefined); }} error={error} hint="They must be able to see each document." />
    </Modal>
  );
}
