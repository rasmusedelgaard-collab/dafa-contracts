// Owner feedback, December 2026: data room for admins only, custom field scope (several contract
// types, departments), payment terms master data, "?" help on More terms, header date filters.
import { afterEach, describe, expect, it, vi } from 'vitest';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { createMockApi } from '../api/mock/mockApi';
import { DEP, USER, departmentId } from '../api/mock/seed';
import { fieldsForType, validateCustomFields } from '../lib/customFields';
import type { CustomFieldDef } from '../api/types';
import { renderApp, renderWith, TODAY } from '../test/renderApp';

afterEach(() => {
  localStorage.clear();
  sessionStorage.clear();
  vi.restoreAllMocks();
});

describe('Data room export is for administrators only', () => {
  it('group management no longer sees the button on Overview; an administrator does', async () => {
    renderApp('/overview', USER.ras);
    await screen.findByRole('heading', { level: 1, name: 'Overview' });
    expect(screen.queryByRole('button', { name: 'Data room export' })).not.toBeInTheDocument();
  });

  it('an administrator sees it', async () => {
    renderApp('/overview', USER.pet);
    expect(await screen.findByRole('button', { name: 'Data room export' })).toBeInTheDocument();
  });

  it('narrows on status, counterparty type and document type, and shows the size before the export', async () => {
    const user = userEvent.setup();
    const api = renderApp('/overview', USER.pet);
    const create = vi.spyOn(api, 'createDataRoomExport');
    await user.click(await screen.findByRole('button', { name: 'Data room export' }));
    const dialog = await screen.findByRole('dialog', { name: 'Data room export' });
    const kindOf = (id: string | null) => api.db.suppliers.find((s) => s.id === id)?.kind;
    const live = api.db.contracts.filter((c) => c.status === 'Active' || c.status === 'NoticeGiven');
    const customers = live.filter((c) => ['Customer', 'CustomerAndSupplier'].includes(kindOf(c.supplierId) ?? ''));
    expect(customers.length).toBeGreaterThan(0);
    expect(customers.length).toBeLessThan(live.length);
    const count = (n: number) => waitFor(() => expect(within(dialog).getByRole('status')).toHaveTextContent(new RegExp(`This export: ${n} documents?, \\d+ files?`)));

    await count(api.db.contracts.filter((c) => c.status !== 'Expired' && c.status !== 'Terminated').length);
    await user.click(within(dialog).getByRole('radio', { name: 'Active only' }));
    await count(live.length);
    await user.click(within(within(dialog).getByRole('group', { name: 'Counterparty type' })).getByRole('checkbox', { name: 'Customer' }));
    await count(customers.length);
    const typeId = customers[0]?.typeId as string;
    const type = api.db.contractTypes.find((t) => t.id === typeId)?.name as string;
    await user.click(within(within(dialog).getByRole('group', { name: 'Document types' })).getByRole('checkbox', { name: type }));
    await count(customers.filter((c) => c.typeId === typeId).length);
    await user.click(within(dialog).getByRole('button', { name: 'Create export' }));
    await waitFor(() => expect(create).toHaveBeenCalled());
    expect(create.mock.calls[0]?.[0].filter).toMatchObject({ status: ['Active', 'NoticeGiven'], counterpartyKind: ['Customer'], typeId: [typeId] });
  });

  it('nothing to export: the button is off', async () => {
    const user = userEvent.setup();
    const api = renderApp('/overview', USER.pet);
    for (const s of api.db.suppliers) if (s.kind === 'Authority') s.kind = 'Other';
    await user.click(await screen.findByRole('button', { name: 'Data room export' }));
    const dialog = await screen.findByRole('dialog', { name: 'Data room export' });
    await user.click(within(dialog).getByRole('checkbox', { name: 'Authority' }));
    await waitFor(() => expect(within(dialog).getByRole('status')).toHaveTextContent('nothing matches'));
    expect(within(dialog).getByRole('button', { name: 'Create export' })).toBeDisabled();
  });
});

describe('Custom field scope: contract types and departments', () => {
  const def: CustomFieldDef = {
    id: 'f1', key: 'itAsset', label: 'IT asset no.', type: 'Text', contractTypeIds: ['t1', 't2'], departmentIds: ['it'],
    required: true, helpText: null, order: 0, options: [], showInRegister: false, showInFilters: false, isActive: true,
  };

  it('applies only to the chosen types and departments', () => {
    expect(fieldsForType([def], 't1', 'it')).toHaveLength(1);
    expect(fieldsForType([def], 't2', 'it')).toHaveLength(1);
    expect(fieldsForType([def], 't3', 'it')).toHaveLength(0);
    expect(fieldsForType([def], 't1', 'purchasing')).toHaveLength(0);
    expect(fieldsForType([{ ...def, departmentIds: [] }], 't1', 'purchasing')).toHaveLength(1);
    expect(fieldsForType([{ ...def, departmentIds: undefined }], 't1', null)).toHaveLength(1);
  });

  it('a value for another department is refused with the reason', () => {
    expect(validateCustomFields([def], 't1', { itAsset: 'A-1' }, true, undefined, undefined, 'purchasing')).toEqual({ 'customFields.itAsset': 'This field does not apply to the department' });
    expect(validateCustomFields([def], 't1', {}, true, undefined, undefined, 'it')).toEqual({ 'customFields.itAsset': 'IT asset no. is required' });
  });

  it('Settings: tick several contract types and a department; the list shows the scope', async () => {
    const user = userEvent.setup();
    const api = renderApp('/settings/custom-fields', USER.pet);
    await user.click(await screen.findByRole('button', { name: 'Add field' }));
    const dialog = await screen.findByRole('dialog', { name: 'Add field' });
    await user.type(within(dialog).getByLabelText('Label'), 'Asset tag');
    const types = within(dialog).getByRole('group', { name: 'Document types' });
    const typeNames = api.db.contractTypes.slice(0, 2).map((t) => t.name);
    for (const name of typeNames) await user.click(within(types).getByRole('checkbox', { name }));
    expect(within(types).getByRole('checkbox', { name: 'All document types' })).not.toBeChecked();
    const departments = within(dialog).getByRole('group', { name: 'Departments' });
    await user.click(within(departments).getByRole('checkbox', { name: 'IT' }));
    await user.click(within(dialog).getByRole('button', { name: 'Save field' }));
    await waitFor(() => expect(api.db.customFields.find((d) => d.key === 'assetTag')).toBeTruthy());
    const saved = api.db.customFields.find((d) => d.key === 'assetTag')!;
    expect(saved.contractTypeIds).toHaveLength(2);
    expect(saved.departmentIds).toEqual([departmentId(DEP.it)]);
    expect(await screen.findByText(new RegExp(`${typeNames[0]}, ${typeNames[1]} · IT`))).toBeInTheDocument();
  });

  it('New contract shows a department-scoped field only for that department', async () => {
    const user = userEvent.setup();
    const api = createMockApi({ today: TODAY, userId: USER.sor });
    api.db.customFields.push({ id: 'cf-it', key: 'itAsset', label: 'IT asset no.', type: 'Text', contractTypeIds: [], departmentIds: [departmentId(DEP.it)], required: false, helpText: null, order: 99, options: [], showInRegister: false, showInFilters: false, isActive: true });
    renderWith(api, '/contracts/new');
    await user.click(await screen.findByRole('button', { name: /without a file/i }));
    await screen.findByRole('heading', { name: 'More terms' });
    const department = screen.getByRole('combobox', { name: 'Department' });
    await user.selectOptions(department, departmentId(DEP.it));
    expect(await screen.findByLabelText(/^IT asset no\./)).toBeInTheDocument();
    const other = api.db.departments.find((d) => d.id !== departmentId(DEP.it) && d.isActive !== false)!;
    await user.selectOptions(department, other.id);
    await waitFor(() => expect(screen.queryByLabelText(/^IT asset no\./)).not.toBeInTheDocument());
  });
});

describe('Payment terms master data', () => {
  it('an administrator adds a term; New contract offers the list', async () => {
    const user = userEvent.setup();
    const api = renderApp('/settings/payment-terms', USER.pet);
    const table = await screen.findByRole('table', { name: 'Payment terms' });
    expect(within(table).getByText('Net 30 days')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Add' }));
    const dialog = await screen.findByRole('dialog', { name: 'Add payment term' });
    await user.type(within(dialog).getByLabelText(/^Name/), 'Net 120 days');
    await user.type(within(dialog).getByLabelText(/^Code/), 'N120');
    await user.click(within(dialog).getByRole('button', { name: 'Save' }));
    expect(await within(table).findByText('Net 120 days')).toBeInTheDocument();
    expect((await api.getLookups()).paymentTerms?.map((t) => t.name)).toContain('Net 120 days');
  });

  it('imports terms from a file: matched on code, then name', async () => {
    const api = createMockApi({ today: TODAY, userId: USER.pet });
    const file = new File(['Code;Name;Days\nN30;Net 30 days net;30\nN75;Net 75 days;75\n'], 'terms.csv', { type: 'text/csv' });
    const session = await api.admin.uploadImport('payment-terms', file);
    const input = { mapping: { code: 'Code', name: 'Name', days: 'Days' }, options: { mode: 'CreateAndUpdate' as const } };
    const preview = await api.admin.previewImport(session.id, input);
    expect(preview.rows.map((r) => r.action)).toEqual(['Update', 'Create']);
    const result = await api.admin.runImport(session.id, input);
    expect(result).toMatchObject({ created: 1, updated: 1 });
    const terms = await api.admin.getPaymentTerms();
    expect(terms.find((t) => t.code === 'N30')?.name).toBe('Net 30 days net');
    expect(terms.find((t) => t.code === 'N75')).toMatchObject({ days: 75, source: 'Import' });
  });

  it('a non-administrator cannot maintain the list', async () => {
    const api = createMockApi({ today: TODAY, userId: USER.jon });
    await expect(api.admin.createPaymentTerm({ code: null, name: 'Nope', days: null, isActive: true })).rejects.toMatchObject({ status: 403 });
  });
});

describe('"?" help on More terms', () => {
  it('each field under More terms has a help button that shows and hides its explanation', async () => {
    const user = userEvent.setup();
    renderApp('/contracts/new', USER.jon);
    await user.click(await screen.findByRole('button', { name: /without a file/i }));
    await screen.findByRole('heading', { name: 'More terms' });
    for (const label of ['Payment terms', 'Governing law', 'Price adjustment', 'Next price adjustment', 'Liability cap', 'Exclusivity', 'Summary']) {
      expect(screen.getByRole('button', { name: `About ${label}` })).toHaveAttribute('aria-expanded', 'false');
    }
    const help = screen.getByRole('button', { name: 'About Liability cap' });
    await user.click(help);
    expect(help).toHaveAttribute('aria-expanded', 'true');
    expect(screen.getByText(/The most either party can be made to pay/)).toBeVisible();
    await user.keyboard('{Escape}');
    expect(help).toHaveAttribute('aria-expanded', 'false');
    // Payment terms are a choice from the list.
    const terms = screen.getByRole('combobox', { name: /^Payment terms/ });
    expect(within(terms).getByRole('option', { name: 'Net 30 days (N30)' })).toBeInTheDocument();
  });
});
