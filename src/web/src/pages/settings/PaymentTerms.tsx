// Payment terms master data (December 2026): the list New contract and Edit details offer.
// Maintained here by hand, or in bulk by a file import or a sync source (for example the ERP).
import { useState } from 'react';
import { useMutation, useQuery } from '@tanstack/react-query';
import { qk, useApi } from '../../app/context';
import type { PaymentTerm, PaymentTermInput } from '../../api/types';
import { Button, ButtonLink, Card, EmptyState, ErrorState, Field, Modal, NumberValueInput, Pill, SkeletonRows, Table, TextInput, useToast } from '../../components';
import { plural } from '../../lib/format';
import { ConfirmDelete, SectionHead } from './common';
import { problemErrors, useRefreshReference } from './Reference';

const EMPTY: PaymentTermInput = { code: null, name: '', days: null, isActive: true };

function TermDialog({ item, onClose }: { item: PaymentTerm | null; onClose: () => void }) {
  const api = useApi();
  const toast = useToast();
  const refresh = useRefreshReference();
  const [d, setD] = useState<PaymentTermInput>(item ? { code: item.code, name: item.name, days: item.days, isActive: item.isActive, order: item.order } : EMPTY);
  const [errors, setErrors] = useState<Record<string, string>>({});
  const save = useMutation({
    mutationFn: () => (item ? api.admin.updatePaymentTerm(item.id, d) : api.admin.createPaymentTerm(d)),
    onSuccess: async () => {
      await refresh();
      toast.show(item ? 'Payment term saved' : 'Payment term added');
      onClose();
    },
    onError: (e) => {
      setErrors(problemErrors(e));
      toast.error(e);
    },
  });
  const submit = () => {
    const found: Record<string, string> = {};
    if (!d.name.trim()) found.name = 'Enter a name';
    if (d.days !== null && (!Number.isInteger(d.days) || d.days < 0 || d.days > 3650)) found.days = 'Whole days between 0 and 3650';
    setErrors(found);
    if (!Object.keys(found).length) save.mutate();
  };
  return (
    <Modal
      title={item ? `Edit "${item.name}"` : 'Add payment term'}
      onClose={onClose}
      onSubmit={submit}
      footer={
        <>
          <Button variant="secondary" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" loading={save.isPending}>
            Save
          </Button>
        </>
      }
    >
      <div className="stack" style={{ gap: 14 }}>
        <Field label="Name" error={errors.name} hint="The text shown and stored on contracts, for example Net 30 days.">
          {(p) => <TextInput {...p} maxLength={100} value={d.name} onChange={(e) => setD({ ...d, name: e.target.value })} />}
        </Field>
        <Field label="Code" optional error={errors.code} hint="The code in the ERP. Imports and sync sources match on it first.">
          {(p) => <TextInput {...p} className="mono" maxLength={40} value={d.code ?? ''} onChange={(e) => setD({ ...d, code: e.target.value || null })} />}
        </Field>
        <Field label="Days" optional error={errors.days} hint="Days until payment, when the term has a fixed number.">
          {(p) => <NumberValueInput {...p} decimals={0} value={d.days} onNumberChange={(n) => setD({ ...d, days: n })} />}
        </Field>
        <label className="check">
          <input type="checkbox" checked={d.isActive} onChange={(e) => setD({ ...d, isActive: e.target.checked })} />
          Active (offered in New contract and Edit details)
        </label>
      </div>
    </Modal>
  );
}

export function PaymentTermsAdmin() {
  const api = useApi();
  const toast = useToast();
  const refresh = useRefreshReference();
  const q = useQuery({ queryKey: qk.admin('payment-terms'), queryFn: () => api.admin.getPaymentTerms() });
  const [editing, setEditing] = useState<PaymentTerm | 'new' | null>(null);
  const [deleting, setDeleting] = useState<PaymentTerm | null>(null);
  const remove = useMutation({
    mutationFn: (t: PaymentTerm) => api.admin.deletePaymentTerm(t.id),
    onSuccess: async () => {
      await refresh();
      setDeleting(null);
      toast.show('Payment term deleted');
    },
    onError: (e) => {
      setDeleting(null);
      toast.error(e);
    },
  });
  return (
    <>
      <SectionHead
        title="Payment terms"
        text="The payment terms people choose from in New contract and Edit details. Add them here, import a file, or keep them in step with the ERP through a sync source. Contracts keep the text they were saved with."
        action={
          <div className="row-flex" style={{ gap: 8 }}>
            <ButtonLink variant="secondary" icon="upload" to="/settings/imports?kind=payment-terms">
              Import
            </ButtonLink>
            <ButtonLink variant="secondary" icon="refresh" to="/settings/sync">
              Sync
            </ButtonLink>
            <Button icon="plus" onClick={() => setEditing('new')}>
              Add
            </Button>
          </div>
        }
      />
      <Card clip>
        {q.isLoading ? (
          <SkeletonRows rows={5} />
        ) : q.isError ? (
          <ErrorState text="The payment terms could not be loaded." onRetry={() => void q.refetch()} />
        ) : (q.data ?? []).length === 0 ? (
          <EmptyState icon="doc" title="No payment terms yet" text="Until you add some, New contract takes payment terms as free text." />
        ) : (
          <Table<PaymentTerm>
            caption="Payment terms"
            rows={q.data ?? []}
            rowKey={(r) => r.id}
            columns={[
              { key: 'n', header: 'Name', render: (r) => <strong>{r.name}</strong> },
              { key: 'c', header: 'Code', render: (r) => <span className="mono secondary">{r.code ?? '–'}</span> },
              { key: 'd', header: 'Days', className: 'num', render: (r) => (r.days === null ? '–' : r.days) },
              { key: 's', header: 'Source', render: (r) => <span className="secondary">{r.source}</span> },
              { key: 'u', header: 'Used on', className: 'num', render: (r) => plural(r.usageCount, 'contract') },
              { key: 'st', header: 'Status', render: (r) => (r.isActive ? <Pill tone="green" small>Active</Pill> : <Pill tone="gray" small>Inactive</Pill>) },
              {
                key: 'a',
                header: '',
                className: 'num',
                render: (r) => (
                  <span className="row-flex" style={{ gap: 4, justifyContent: 'flex-end' }}>
                    <Button variant="ghost" size="sm" iconOnly icon="edit" aria-label={`Edit ${r.name}`} onClick={() => setEditing(r)} />
                    <Button variant="ghost" size="sm" iconOnly icon="trash" aria-label={`Delete ${r.name}`} onClick={() => setDeleting(r)} />
                  </span>
                ),
              },
            ]}
          />
        )}
      </Card>
      {editing ? <TermDialog item={editing === 'new' ? null : editing} onClose={() => setEditing(null)} /> : null}
      {deleting ? (
        <ConfirmDelete
          title={`Delete "${deleting.name}"?`}
          text={deleting.usageCount > 0 ? `${plural(deleting.usageCount, 'contract')} keep this text; it is no longer offered for new contracts. To pause it, make it inactive instead.` : 'It is no longer offered for new contracts.'}
          pending={remove.isPending}
          onConfirm={() => remove.mutate(deleting)}
          onClose={() => setDeleting(null)}
        />
      ) : null}
    </>
  );
}
