// Settings > DAFA standard (December 2026): the limits every document is compared with. A value
// outside a limit is flagged in the form and to the approver; it never blocks a document by itself.
import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { qk, useApi, useAppConfig, useLookups } from '../../app/context';
import type { ContractSide, Id, StandardOperator, StandardRule, StandardRuleInput } from '../../api/types';
import { Button, Card, EmptyState, ErrorState, Field, Modal, NumberValueInput, Pill, Select, SkeletonRows, Table, Textarea, TextInput, useToast } from '../../components';
import { CATEGORY_NAME, SIDE_OPTIONS, typeOptions, typesInCategories } from '../../lib/sides';
import { describeStandard, describeStandardScope, OPERATOR_LABEL, operatorsOf, standardFields, type StandardField } from '../../lib/standard';
import { ConfirmDelete, SectionHead } from './common';
import { problemErrors } from './Reference';

const EMPTY: StandardRuleInput = {
  field: 'paymentTerms', operator: 'AtLeast', minValue: null, maxValue: null, values: [], side: 'Buy', typeId: null, entityId: null, departmentId: null,
  severity: 'Medium', reasonRequired: true, description: null, guidance: null, isActive: true,
};
const SEVERITIES = [
  { value: 'High', label: 'High' },
  { value: 'Medium', label: 'Medium' },
  { value: 'Low', label: 'Low' },
];
const SEVERITY_TONE = { High: 'red', Medium: 'amber', Low: 'blue' } as const;

/** Words are typed with commas between them. */
const toWords = (text: string) => text.split(',').map((w) => w.trim()).filter(Boolean);

function RuleDialog({ rule, fields, onSaved, onClose }: { rule: StandardRule | null; fields: StandardField[]; onSaved: () => Promise<unknown>; onClose: () => void }) {
  const api = useApi();
  const toast = useToast();
  const lookups = useLookups();
  const [d, setD] = useState<StandardRuleInput>(() => {
    if (!rule) return EMPTY;
    const { id: _id, fieldLabel: _label, standard: _standard, ...input } = rule;
    return input;
  });
  const [words, setWords] = useState((rule?.values ?? []).join(', '));
  const [errors, setErrors] = useState<Record<string, string>>({});
  const patch = (p: Partial<StandardRuleInput>) => setD((x) => ({ ...x, ...p }));
  const field = fields.find((f) => f.key === d.field);
  const usesMin = d.operator === 'AtLeast' || d.operator === 'Between';
  const usesMax = d.operator === 'AtMost' || d.operator === 'Between';
  const input: StandardRuleInput = {
    ...d,
    minValue: usesMin ? d.minValue : null,
    maxValue: usesMax ? d.maxValue : null,
    values: d.operator === 'Contains' ? toWords(words) : d.operator === 'OneOf' || d.operator === 'YesNo' ? d.values : [],
    description: d.description?.trim() || null,
    guidance: d.guidance?.trim() || null,
  };

  const save = useMutation({
    mutationFn: () => (rule ? api.admin.updateStandardRule(rule.id, input) : api.admin.createStandardRule(input)),
    onSuccess: async () => {
      await onSaved();
      toast.show(rule ? 'Rule saved' : 'Rule added');
      onClose();
    },
    onError: (e) => {
      setErrors(problemErrors(e));
      toast.error(e);
    },
  });

  const submit = () => {
    const found: Record<string, string> = {};
    if (!field) found.field = 'Choose a field';
    if (usesMin && input.minValue === null) found.minValue = 'Enter a number';
    if (usesMax && input.maxValue === null) found.maxValue = 'Enter a number';
    if (d.operator === 'Between' && input.minValue !== null && input.maxValue !== null && input.minValue > input.maxValue) found.maxValue = 'Must not be below the lower limit';
    if (d.operator === 'Contains' && input.values.length === 0) found.values = 'Enter at least one word';
    if (d.operator === 'OneOf' && input.values.length === 0) found.values = 'Choose at least one option';
    if (d.operator === 'YesNo' && input.values.length === 0) found.values = 'Choose yes or no';
    setErrors(found);
    if (Object.keys(found).length) window.setTimeout(() => document.querySelector<HTMLElement>('.modal [aria-invalid="true"]')?.focus(), 0);
    else save.mutate();
  };

  const chooseField = (key: string) => {
    const kind = fields.find((f) => f.key === key)?.kind ?? 'Number';
    const operators = operatorsOf(kind);
    patch({ field: key, operator: operators.includes(d.operator) ? d.operator : operators[0]!, values: [] });
    setWords('');
  };
  const chooseSide = (side: string) => {
    const typeFits = !d.typeId || !side || lookups.contractTypes.find((t) => t.id === d.typeId)?.side === side;
    patch({ side: (side || null) as ContractSide | null, ...(typeFits ? {} : { typeId: null }) });
  };

  const unit = field?.unit ? ` (${field.unit})` : '';
  const pick = (label: string, key: 'entityId' | 'departmentId', list: { id: Id; name: string }[], placeholder: string) => (
    <Field label={label} optional error={errors[key]}>
      {(p) => <Select {...p} value={d[key] ?? ''} placeholder={placeholder} options={list.map((x) => ({ value: x.id, label: x.name }))} onChange={(e) => patch({ [key]: e.target.value || null })} />}
    </Field>
  );

  return (
    <Modal
      wide
      title={rule ? `Edit rule: ${rule.fieldLabel}` : 'Add rule'}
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
      <div className="form-grid form-grid--flat">
        <h3 className="form-section">Standard</h3>
        <Field label="Field" error={errors.field}>
          {(p) => <Select {...p} value={d.field} options={fields.map((f) => ({ value: f.key, label: f.label }))} onChange={(e) => chooseField(e.target.value)} />}
        </Field>
        <Field label="Limit" error={errors.operator}>
          {(p) => <Select {...p} value={d.operator} options={operatorsOf(field?.kind ?? 'Number').map((o) => ({ value: o, label: OPERATOR_LABEL[o] }))} onChange={(e) => patch({ operator: e.target.value as StandardOperator })} />}
        </Field>
        {usesMin ? (
          <Field label={`${d.operator === 'Between' ? 'From' : 'At least'}${unit}`} error={errors.minValue}>
            {(p) => <NumberValueInput {...p} value={d.minValue} onNumberChange={(n) => patch({ minValue: n })} />}
          </Field>
        ) : null}
        {usesMax ? (
          <Field label={`${d.operator === 'Between' ? 'To' : 'At most'}${unit}`} error={errors.maxValue}>
            {(p) => <NumberValueInput {...p} value={d.maxValue} onNumberChange={(n) => patch({ maxValue: n })} />}
          </Field>
        ) : null}
        {d.operator === 'Contains' ? (
          <Field label="Words" className="form-grid__full" error={errors.values} hint="Separate them with commas. The value is within the standard when it contains one of them, so add the word in each contract language.">
            {(p) => <Textarea {...p} rows={2} value={words} onChange={(e) => setWords(e.target.value)} />}
          </Field>
        ) : null}
        {d.operator === 'YesNo' ? (
          <Field label="Standard answer" error={errors.values}>
            {(p) => <Select {...p} value={d.values[0] ?? ''} placeholder="Choose" options={[{ value: 'yes', label: 'Yes' }, { value: 'no', label: 'No' }]} onChange={(e) => patch({ values: e.target.value ? [e.target.value] : [] })} />}
          </Field>
        ) : null}
        {d.operator === 'OneOf' ? (
          <fieldset className="field form-grid__full" style={{ border: 0, padding: 0, margin: 0 }}>
            <legend className="field__label">Options within the standard</legend>
            <div className="check-row">
              {(field?.options ?? []).map((o) => (
                <label key={o} className="check">
                  <input type="checkbox" checked={d.values.includes(o)} onChange={(e) => patch({ values: e.target.checked ? [...d.values, o] : d.values.filter((x) => x !== o) })} />
                  {o}
                </label>
              ))}
            </div>
            {errors.values ? (
              <span className="field__error" role="alert">
                {errors.values}
              </span>
            ) : null}
          </fieldset>
        ) : null}

        <h3 className="form-section">Applies to</h3>
        <Field label={CATEGORY_NAME} optional error={errors.side}>
          {(p) => <Select {...p} value={d.side ?? ''} placeholder="All categories" options={SIDE_OPTIONS} onChange={(e) => chooseSide(e.target.value)} />}
        </Field>
        <Field label="Document type" optional error={errors.typeId}>
          {(p) => <Select {...p} value={d.typeId ?? ''} placeholder="All types" options={typeOptions(typesInCategories(lookups.contractTypes, d.side))} onChange={(e) => patch({ typeId: e.target.value || null })} />}
        </Field>
        {pick('Legal entity', 'entityId', lookups.entities, 'All legal entities')}
        {pick('Department', 'departmentId', lookups.departments, 'All departments')}

        <h3 className="form-section">When a value is outside</h3>
        <Field label="Severity" error={errors.severity}>
          {(p) => (
            <Select
              {...p}
              value={d.severity}
              options={SEVERITIES}
              onChange={(e) => {
                const severity = e.target.value as StandardRuleInput['severity'];
                patch({ severity, reasonRequired: severity !== 'Low' });
              }}
            />
          )}
        </Field>
        <div className="field" style={{ justifyContent: 'center' }}>
          <label className="check">
            <input type="checkbox" checked={d.reasonRequired} onChange={(e) => patch({ reasonRequired: e.target.checked })} />
            Ask for a reason before submission
          </label>
          <label className="check">
            <input type="checkbox" checked={d.isActive} onChange={(e) => patch({ isActive: e.target.checked })} />
            Active
          </label>
        </div>
        <Field label="Shown as" optional className="form-grid__full" error={errors.description} hint={`Users see: ${describeStandard(input, field ?? { unit: '' }) || '–'}`}>
          {(p) => <TextInput {...p} maxLength={200} value={d.description ?? ''} placeholder="Leave empty to show the limit" onChange={(e) => patch({ description: e.target.value })} />}
        </Field>
        <Field label="Guidance" optional className="form-grid__full" error={errors.guidance} hint="Shown with the flag, for example what to offer instead or who to ask.">
          {(p) => <Textarea {...p} rows={2} maxLength={1000} value={d.guidance ?? ''} onChange={(e) => patch({ guidance: e.target.value })} />}
        </Field>
      </div>
    </Modal>
  );
}

export function DafaStandard() {
  const api = useApi();
  const toast = useToast();
  const client = useQueryClient();
  const lookups = useLookups();
  const config = useAppConfig();
  const fields = standardFields(config.customFields.filter((f) => f.isActive));
  const q = useQuery({ queryKey: qk.admin('standard-rules'), queryFn: () => api.admin.getStandardRules() });
  const [editing, setEditing] = useState<StandardRule | 'new' | null>(null);
  const [deleting, setDeleting] = useState<StandardRule | null>(null);
  // Drafts are compared with the current rules, so open forms and documents are read again.
  const refresh = () => Promise.all([client.invalidateQueries({ queryKey: ['admin'] }), client.invalidateQueries({ queryKey: ['standard-check'] }), client.invalidateQueries({ queryKey: ['contracts'] })]);
  const remove = useMutation({
    mutationFn: (r: StandardRule) => api.admin.deleteStandardRule(r.id),
    onSuccess: async () => {
      await refresh();
      setDeleting(null);
      toast.show('Rule deleted');
    },
    onError: (e) => {
      setDeleting(null);
      toast.error(e);
    },
  });
  const nameOf = (r: StandardRule) => `${r.fieldLabel}, ${describeStandardScope(r, lookups)}`;
  return (
    <>
      <SectionHead
        title="DAFA standard"
        text="The terms DAFA wants in its contracts. A value outside the standard is flagged while the document is filled in and shown to the approver with the reason. A flag never blocks a document, but it can ask for a reason before submission. When several rules fit, the most specific one counts."
        action={
          <Button icon="plus" onClick={() => setEditing('new')}>
            Add rule
          </Button>
        }
      />
      <Card clip>
        {q.isLoading ? (
          <SkeletonRows rows={6} />
        ) : q.isError ? (
          <ErrorState text="The rules could not be loaded." onRetry={() => void q.refetch()} />
        ) : (q.data ?? []).length === 0 ? (
          <EmptyState icon="doc" title="No rules yet" text="Until you add one, no document is compared with a standard." />
        ) : (
          <Table<StandardRule>
            caption="DAFA standard rules"
            rows={q.data ?? []}
            rowKey={(r) => r.id}
            columns={[
              { key: 'f', header: 'Field', render: (r) => <strong>{r.fieldLabel}</strong> },
              { key: 'l', header: 'Standard', render: (r) => r.standard },
              { key: 'a', header: 'Applies to', render: (r) => <span className="secondary">{describeStandardScope(r, lookups)}</span> },
              { key: 's', header: 'Severity', render: (r) => <Pill tone={SEVERITY_TONE[r.severity]} small>{r.severity}</Pill> },
              { key: 'r', header: 'Reason', render: (r) => <span className="secondary">{r.reasonRequired ? 'Required' : 'Optional'}</span> },
              { key: 'st', header: 'Status', render: (r) => (r.isActive ? <Pill tone="green" small>Active</Pill> : <Pill tone="gray" small>Inactive</Pill>) },
              {
                key: 'x',
                header: '',
                className: 'num',
                render: (r) => (
                  <span className="row-flex" style={{ gap: 4, justifyContent: 'flex-end' }}>
                    <Button variant="ghost" size="sm" iconOnly icon="edit" aria-label={`Edit ${nameOf(r)}`} onClick={() => setEditing(r)} />
                    <Button variant="ghost" size="sm" iconOnly icon="trash" aria-label={`Delete ${nameOf(r)}`} onClick={() => setDeleting(r)} />
                  </span>
                ),
              },
            ]}
          />
        )}
      </Card>
      <p className="caption">Drafts are compared with the current rules. Submitted documents keep the result the approvers saw.</p>
      {editing ? <RuleDialog rule={editing === 'new' ? null : editing} fields={fields} onSaved={refresh} onClose={() => setEditing(null)} /> : null}
      {deleting ? (
        <ConfirmDelete title="Delete this rule?" text={`${nameOf(deleting)}: ${deleting.standard}. Drafts are no longer compared with it; submitted documents keep their result.`} pending={remove.isPending} onConfirm={() => remove.mutate(deleting)} onClose={() => setDeleting(null)} />
      ) : null}
    </>
  );
}
