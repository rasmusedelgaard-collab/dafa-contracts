import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { qk, useApi } from '../../app/context';
import type { ContractSide, DepartmentAdmin, DepartmentInputV4, NamedRef, NamedRefV3, NameInput } from '../../api/types';
import { Button, Card, EmptyState, ErrorState, Field, Modal, Pill, Segmented, Select, SkeletonRows, TextInput, useToast } from '../../components';
import { plural } from '../../lib/format';
import { validateName } from '../../lib/settingsForms';
import { CATEGORY_NAME, SIDE_HINT, SIDE_LABEL, SIDE_OPTIONS, SIDE_TONE, SIDES, sideOf } from '../../lib/sides';
import { ConfirmDelete, SectionHead } from './common';
import { MoveDocumentsDialog } from './MoveDocumentsDialog';

interface NamedListProps {
  resource: string;
  title: string;
  text: string;
  /** "department", "contract type" */
  noun: string;
  list: () => Promise<NamedRef[]>;
  create: (input: NameInput) => Promise<NamedRef>;
  update: (id: string, input: NameInput) => Promise<NamedRef>;
  remove: (id: string) => Promise<void>;
  /** Release 3: deactivate instead of deleting (`isActive` in the update body). */
  setActive?: (id: string, input: { name: string; isActive: boolean }) => Promise<NamedRef>;
  /**
   * Fields of the item that every update must send along. `PUT` replaces the whole item on the
   * API: a field that is left out is cleared, so a rename must repeat what it does not change.
   */
  keep?: (item: NamedRef) => object;
  /** December 2026, contract types: the dialog and the list show the side (buy, sell, neutral). */
  withSide?: boolean;
}

function NameDialog({
  noun,
  item,
  existing,
  onSave,
  pending,
  onClose,
  withSide,
  defaultSide,
}: {
  noun: string;
  item: NamedRef | null;
  defaultSide?: ContractSide;
  existing: NamedRef[];
  onSave: (name: string, side?: ContractSide) => void;
  pending: boolean;
  onClose: () => void;
  withSide?: boolean;
}) {
  const [name, setName] = useState(item?.name ?? '');
  const [side, setSide] = useState<ContractSide>(item ? sideOf(item as NamedRefV3) : (defaultSide ?? 'Buy'));
  const [error, setError] = useState<string>();
  const submit = () => {
    const found = validateName(name, existing, item?.id);
    setError(found);
    if (!found) onSave(name.trim(), withSide ? side : undefined);
  };
  return (
    <Modal
      title={item ? (withSide ? `Edit ${noun}` : `Rename ${noun}`) : `Add ${noun}`}
      onClose={onClose}
      onSubmit={submit}
      footer={
        <>
          <Button variant="secondary" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" loading={pending}>
            {item ? 'Save' : `Add ${noun}`}
          </Button>
        </>
      }
    >
      <Field label="Name" error={error}>
        {(p) => (
          <TextInput
            {...p}
            data-autofocus=""
            value={name}
            maxLength={80}
            onChange={(e) => {
              setName(e.target.value);
              if (error) setError(undefined);
            }}
          />
        )}
      </Field>
      {withSide ? (
        <Field label={CATEGORY_NAME} hint={SIDE_HINT[side]}>
          {(p) => <Select {...p} value={side} onChange={(e) => setSide(e.target.value as ContractSide)} options={SIDE_OPTIONS} />}
        </Field>
      ) : null}
    </Modal>
  );
}

function NamedList({ resource, title, text, noun, list, create, update, remove, setActive, keep, withSide }: NamedListProps) {
  const client = useQueryClient();
  const toast = useToast();
  const [editing, setEditing] = useState<NamedRef | 'new' | null>(null);
  const [deleting, setDeleting] = useState<NamedRef | null>(null);
  const [moving, setMoving] = useState<NamedRefV3 | null>(null);
  const items = useQuery({ queryKey: qk.admin(resource), queryFn: list });
  // Contract types: shown by category (Suppliers, Customers, Others), with a filter.
  const [category, setCategory] = useState<ContractSide | 'All'>('All');
  const rows = withSide
    ? [...(items.data ?? [])]
        .filter((item) => category === 'All' || sideOf(item as NamedRefV3) === category)
        .sort((a, b) => SIDES.indexOf(sideOf(a as NamedRefV3)) - SIDES.indexOf(sideOf(b as NamedRefV3)))
    : (items.data ?? []);

  const changed = async (message: string) => {
    // The register filters and every form read these lists from `lookups`.
    await Promise.all([client.invalidateQueries({ queryKey: qk.admin(resource) }), client.invalidateQueries({ queryKey: qk.lookups }), client.invalidateQueries({ queryKey: qk.admin('audit') })]);
    toast.show(message);
    setEditing(null);
    setDeleting(null);
  };
  const save = useMutation({
    mutationFn: ({ name, side }: { name: string; side?: ContractSide }) => {
      const extra = side ? { side } : {};
      return editing && editing !== 'new' ? update(editing.id, { ...keep?.(editing), name, ...extra }) : create({ name, ...extra });
    },
    onSuccess: (saved) => changed(editing === 'new' ? `Added ${saved.name}` : withSide ? `Saved ${saved.name}` : `Renamed to ${saved.name}`),
    onError: (e) => toast.error(e),
  });
  const activate = useMutation({
    mutationFn: (item: NamedRef & { isActive?: boolean }) => (setActive ? setActive(item.id, { ...keep?.(item), name: item.name, isActive: item.isActive === false }) : Promise.reject(new Error('Not supported'))),
    onSuccess: (saved) => changed(`${saved.name} is ${(saved as { isActive?: boolean }).isActive === false ? 'inactive' : 'active'}`),
    onError: (e) => toast.error(e),
  });
  const del = useMutation({
    mutationFn: (item: NamedRef) => remove(item.id),
    onSuccess: (_d, item) => changed(`Deleted ${item.name}`),
    onError: (e) => {
      toast.error(e);
      setDeleting(null);
    },
  });

  const capital = `${noun.charAt(0).toUpperCase()}${noun.slice(1)}`;
  return (
    <>
      <SectionHead
        title={title}
        text={text}
        action={
          <Button size="md" icon="plus" onClick={() => setEditing('new')}>
            Add {noun}
          </Button>
        }
      />
      {withSide && (items.data ?? []).length ? (
        <div className="toolbar" style={{ marginBottom: 12 }}>
          <Segmented
            ariaLabel={CATEGORY_NAME}
            options={[{ value: 'All' as const, label: `All (${items.data?.length ?? 0})` }, ...SIDES.map((s) => ({ value: s, label: `${SIDE_LABEL[s]} (${(items.data ?? []).filter((i) => sideOf(i as NamedRefV3) === s).length})` }))]}
            value={category}
            onChange={setCategory}
          />
        </div>
      ) : null}
      <Card clip>
        {items.isLoading ? (
          <SkeletonRows rows={5} label={`Loading ${title.toLowerCase()}`} />
        ) : items.isError ? (
          <ErrorState text={`The ${title.toLowerCase()} could not be loaded.`} onRetry={() => void items.refetch()} />
        ) : (items.data ?? []).length === 0 ? (
          <EmptyState compact title={`No ${title.toLowerCase()} yet`} text={`Add the first ${noun}.`} />
        ) : (
          <ul aria-label={title}>
            {rows.map((item, i) => (
              <li key={item.id} className={`list-row${withSide ? ' list-row--type' : ''}`} style={i === 0 ? { borderTop: 0 } : undefined}>
                <span className="kv__v spacer">
                  {item.name} {(item as { isActive?: boolean }).isActive === false ? <Pill tone="gray" small>Inactive</Pill> : null}
                </span>
                {withSide && (item as NamedRefV3).documentCount !== undefined ? <span className="caption">{plural((item as NamedRefV3).documentCount ?? 0, 'document')}</span> : null}
                {withSide ? (
                  <Pill tone={SIDE_TONE[sideOf(item as NamedRefV3)]} small>
                    {SIDE_LABEL[sideOf(item as NamedRefV3)]}
                  </Pill>
                ) : null}
                {withSide && (item as NamedRefV3).documentCount ? (
                  <Button variant="ghost" size="sm" onClick={() => setMoving(item as NamedRefV3)} aria-label={`Move documents from ${item.name}`}>
                    Move documents
                  </Button>
                ) : null}
                {setActive ? (
                  <Button variant="ghost" size="sm" loading={activate.isPending && activate.variables?.id === item.id} onClick={() => activate.mutate(item)}>
                    {(item as { isActive?: boolean }).isActive === false ? 'Activate' : 'Deactivate'}
                  </Button>
                ) : null}
                <Button variant="ghost" size="sm" icon="edit" onClick={() => setEditing(item)} aria-label={`${withSide ? 'Edit' : 'Rename'} ${item.name}`}>
                  {withSide ? 'Edit' : 'Rename'}
                </Button>
                <Button variant="ghost" size="sm" icon="trash" iconOnly onClick={() => setDeleting(item)} aria-label={`Delete ${item.name}`} />
              </li>
            ))}
          </ul>
        )}
      </Card>
      {editing ? <NameDialog noun={noun} item={editing === 'new' ? null : editing} existing={items.data ?? []} pending={save.isPending} withSide={withSide} defaultSide={category === 'All' ? undefined : category} onSave={(name, side) => save.mutate({ name, side })} onClose={() => setEditing(null)} /> : null}
      {deleting ? (
        <ConfirmDelete
          title={`Delete ${deleting.name}?`}
          text={
            withSide
              ? 'A type that is used by documents cannot be deleted: move them first. The type’s own approval, DAFA standard, retention, field and reminder rules are deleted with it. This cannot be undone.'
              : `${capital}s that are used by contracts cannot be deleted. This cannot be undone.`
          }
          pending={del.isPending}
          onConfirm={() => del.mutate(deleting)}
          onClose={() => setDeleting(null)}
        />
      ) : null}
      {moving ? <MoveDocumentsDialog source={moving} types={(items.data ?? []) as NamedRefV3[]} onClose={() => setMoving(null)} /> : null}
    </>
  );
}

/**
 * What a department update repeats (review finding H1): the API sets the SharePoint library and
 * the Entra group "as given, null clears", so renaming or (de)activating without them would
 * unlink the department. They are edited under Settings > Access mapping.
 */
function departmentLinkFields(item: DepartmentAdmin): Pick<DepartmentInputV4, 'isActive' | 'documentLibrary' | 'groupId'> {
  return { isActive: item.isActive, documentLibrary: item.documentLibrary ?? null, groupId: item.groupId ?? null };
}

export function Departments() {
  const api = useApi();
  return (
    <NamedList
      resource="departments"
      title="Departments"
      noun="department"
      text="Departments cut across all legal entities: members of a department see its contracts in every entity. In production each department gets a document library in every entity site."
      list={api.admin.getDepartments}
      create={api.admin.createDepartment}
      update={api.admin.updateDepartment}
      remove={api.admin.deleteDepartment}
      setActive={api.admin.updateDepartmentV3}
      keep={departmentLinkFields}
    />
  );
}

export function ContractTypes() {
  const api = useApi();
  return (
    <NamedList
      resource="contract-types"
      title="Document types"
      noun="document type"
      text="The type decides which approval rule and which retention rule apply to a contract. Its contract category (Supplier, Customer or Other: a fixed list, apart from the counterparty kinds) keeps supplier contracts (spend) and customer contracts (revenue) apart in the register, search, the overview, approvals and the data room, and narrows the type lists when a category is chosen. HR contracts are out of scope."
      list={api.admin.getContractTypes}
      create={api.admin.createContractType}
      update={api.admin.updateContractType}
      remove={api.admin.deleteContractType}
      setActive={api.admin.updateContractTypeV3}
      keep={(item) => ({ isActive: (item as NamedRefV3).isActive, side: sideOf(item as NamedRefV3) })}
      withSide
    />
  );
}
