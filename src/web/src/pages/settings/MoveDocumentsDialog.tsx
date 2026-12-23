import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { qk, useApi } from '../../app/context';
import type { ContractSide, ContractTypeUsage, NamedRefV3 } from '../../api/types';
import { Button, ErrorState, Field, Modal, Select, SkeletonRows, useToast } from '../../components';
import { plural } from '../../lib/format';
import { SIDE_LABEL, SIDES, sideOf } from '../../lib/sides';

const COUNTS_AS: Record<ContractSide, string> = { Buy: 'spend', Sell: 'revenue', Neutral: 'neither spend nor revenue' };

/** The type's own rules, in words; they stay behind and go when the type is deleted. */
function ownRules(u: ContractTypeUsage): string[] {
  return [
    ...u.approvalRules.map((n) => `approval rule “${n}”`),
    ...(u.standardRules ? [plural(u.standardRules, 'DAFA standard rule')] : []),
    ...(u.hasRetentionRule ? ['retention rule'] : []),
    ...(u.hasFieldRules ? ['field rules'] : []),
    ...(u.hasReminderSchedule ? ['reminder schedule'] : []),
  ];
}

/** Settings > Document types: give every document of one type another type, so the emptied type can be deleted. */
export function MoveDocumentsDialog({ source, types, onClose }: { source: NamedRefV3; types: NamedRefV3[]; onClose: () => void }) {
  const api = useApi();
  const client = useQueryClient();
  const toast = useToast();
  const [targetId, setTargetId] = useState('');
  const [remove, setRemove] = useState(source.isActive === false);
  const [error, setError] = useState<string>();
  const usage = useQuery({ queryKey: [...qk.admin('contract-types'), source.id, 'usage'], queryFn: () => api.admin.getContractTypeUsage(source.id) });
  const target = types.find((t) => t.id === targetId);
  const u = usage.data;
  const movable = u ? u.documents - u.inApproval : 0;
  const canDelete = !!u && u.inApproval === 0;

  const move = useMutation({
    mutationFn: () => api.admin.moveContractType(source.id, { targetId, deleteAfter: remove && canDelete }),
    onSuccess: async (r) => {
      // The type is shown on every list, record, figure and rule, so everything is read again.
      await client.invalidateQueries();
      toast.show(`Moved ${plural(r.moved, 'document')} to ${target?.name ?? 'the new type'}${r.deleted ? ` and deleted ${source.name}` : ''}${r.inApproval ? `. ${r.inApproval} in approval stayed` : ''}`);
      onClose();
    },
    onError: (e) => toast.error(e),
  });
  const submit = () => {
    if (!targetId) setError('Choose the type to move the documents to.');
    else if (movable > 0) move.mutate();
  };

  const rules = u ? ownRules(u) : [];
  const follows = u ? [...u.customFields, ...u.templates] : [];
  return (
    <Modal
      title={`Move documents from ${source.name}`}
      onClose={onClose}
      onSubmit={submit}
      footer={
        <>
          <Button variant="secondary" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" loading={move.isPending} disabled={movable === 0}>
            {remove && canDelete ? 'Move and delete type' : `Move ${plural(movable, 'document')}`}
          </Button>
        </>
      }
    >
      {usage.isError ? (
        <ErrorState text="The use of this type could not be loaded." onRetry={() => void usage.refetch()} />
      ) : !u ? (
        <SkeletonRows rows={3} label="Loading what uses the type" />
      ) : (
        <div className="stack" style={{ gap: 14 }}>
          <Field label="Move to" error={error}>
            {(p) => (
              <Select
                {...p}
                data-autofocus=""
                value={targetId}
                placeholder="Choose a document type"
                onChange={(e) => {
                  setTargetId(e.target.value);
                  setError(undefined);
                }}
                options={SIDES.flatMap((s) => types.filter((t) => t.id !== source.id && t.isActive !== false && sideOf(t) === s).map((t) => ({ value: t.id, label: `${SIDE_LABEL[s]}: ${t.name}` })))}
              />
            )}
          </Field>
          <p>
            <strong>{plural(movable, 'document')}</strong> will change type, including ended ones. You cannot undo this in one step.
          </p>
          {target && sideOf(target) !== sideOf(source) ? (
            <p role="status">
              <strong>Figures change:</strong> these documents count as {COUNTS_AS[sideOf(source)]} today and will count as {COUNTS_AS[sideOf(target)]}.
            </p>
          ) : null}
          <p className="secondary">
            From then on the documents follow the new type’s approval, DAFA standard, retention, field and reminder rules. Approvals already given stay valid.
            {follows.length ? ` These custom fields and templates will also apply to the new type: ${follows.join(', ')}.` : ''}
          </p>
          {u.inApproval > 0 ? (
            <p role="status">
              {plural(u.inApproval, 'document')} in approval cannot change now, so the type cannot be deleted yet. Move again when the approval is finished.
            </p>
          ) : (
            <label className="check">
              <input type="checkbox" checked={remove} onChange={(e) => setRemove(e.target.checked)} />
              <span>
                Delete {source.name} afterwards{rules.length ? `, with its ${rules.join(', ')}` : ''}
              </span>
            </label>
          )}
        </div>
      )}
    </Modal>
  );
}
