import { useId, useState, type ReactNode } from 'react';
import { listDays, useAppConfig, useLookups, useReminderSettings } from '../app/context';
import { fieldsForType, rulesForType } from '../lib/customFields';
import { CustomFieldInput, TagPicker } from './CustomFields';
import { CounterpartyPicker, PersonPicker } from './Pickers';
import type { LookupUser } from '../api/types';
import { Button, Field, NumberInput, Pill, Segmented, Select, Textarea, TextInput } from '../components';
import { canonicalAmount } from '../lib/displayFormat';
import { CATEGORY_NAME, SIDE_HINT, SIDE_OPTIONS, sideOf, typesInCategories } from '../lib/sides';

/** Older drafts and AI suggestions may hold "1,250,000": keep digits and the "." decimal. */
const toCanonical = (text: string) => (/^-?\d*(\.\d*)?$/.test(text) ? text : canonicalAmount(text.replace(/,/g, ''), 2, 'en-US'));
import type { ContractDraft, DraftErrors, DraftField } from '../lib/validation';
import { formFieldOf, isOutside } from '../lib/standard';
import { StandardFlags, useStandardCheck } from './Standard';

/** Explanations behind the "?" of each field under More terms (December 2026). */
const MORE_TERMS_HELP = {
  paymentTerms: 'When invoices fall due, as agreed in the contract, for example Net 30 days. The list is the group standard that an administrator keeps in Settings.',
  governingLaw: 'The law that applies to the contract, for example Danish law. It decides how the contract is read and where disputes are settled.',
  priceAdjustment: 'How and when prices may change during the term, for example once a year by a consumer price index, or fixed prices.',
  priceAdjustmentDate: 'The date of the next agreed price change, so it can be planned for and checked against the invoice.',
  liabilityCapMonths: 'The liability cap as a number of months of fees, so it can be compared with the DAFA standard. Leave empty if the cap is set in another way, and describe it under Liability cap.',
  liabilityCap: 'The most either party can be made to pay in damages under the contract, for example 12 months of fees. Leave empty if the contract sets no cap.',
  exclusivity: 'Whether DAFA or the counterparty may only deal with each other for the products or area covered. Write None if there is no exclusivity.',
  summary: 'A plain-language overview for colleagues who have not read the contract: what is bought or sold, the main obligations and anything unusual.',
} as const;

export interface SuggestionState {
  /** Fields holding a suggestion the user has not accepted or changed. */
  pending: ReadonlySet<string>;
  accepted: ReadonlySet<string>;
  onAccept: (field: DraftField) => void;
  /** December 2026: per field, what to check before accepting (shown under the field while it is pending). */
  notes?: Readonly<Record<string, string>>;
}

export interface ContractFormProps {
  draft: ContractDraft;
  errors: DraftErrors;
  /**
   * One update per user action. A field that sets two values at once (the counterparty name and
   * the matched supplier) sends them in one patch, so neither is lost to a stale draft.
   */
  onPatch: (patch: Partial<ContractDraft>) => void;
  suggestions?: SuggestionState;
  /** Renders the form without card padding (inside a dialog). */
  flat?: boolean;
  /** Field names from `ContractDetail.lockedFields`: shown, but disabled and marked "Locked". */
  lockedFields?: string[];
  /** New contract: apply the type's default values (Settings > Field rules) when the type is chosen. */
  applyTypeDefaults?: boolean;
  /** Show the tag picker (New contract and Edit details when the user may tag). */
  showTags?: boolean;
  /**
   * Edit details on an older or imported contract that has no master counterparty: the name the
   * contract keeps until a counterparty is picked from the list.
   */
  storedCounterparty?: string | null;
  /** Compare with the DAFA standard and ask for reasons (default). Off for a document that has left Draft: its result is stored. */
  checkStandard?: boolean;
}

const YES_NO = [
  { value: 'yes', label: 'Yes' },
  { value: 'no', label: 'No' },
];
const toYesNo = (v: boolean | null) => (v === null ? null : v ? 'yes' : 'no');

interface FieldMarks {
  tag?: ReactNode;
  after?: ReactNode;
  suggested: boolean;
  note?: string;
}

/** The contract details form, shared by New contract (step 2) and Edit details. */
export function ContractForm({ draft, errors, onPatch, suggestions, flat, lockedFields, applyTypeDefaults, showTags, storedCounterparty, checkStandard = true }: ContractFormProps) {
  const standard = useStandardCheck(draft, checkStandard);
  const onChange = <K extends DraftField>(field: K, value: ContractDraft[K]) => onPatch({ [field]: value } as Partial<ContractDraft>);
  const locked = (field: string) => lockedFields?.includes(field) ?? false;
  const reminderSettings = useReminderSettings();
  const lookups = useLookups();
  const config = useAppConfig();
  const typeRules = rulesForType(config.fieldRules, draft.typeId);
  // The contract category narrows the type list. It is not stored: a contract takes the category of its type.
  const chosenType = lookups.contractTypes.find((t) => t.id === draft.typeId);
  const [pickedCategory, setPickedCategory] = useState('');
  const category = chosenType ? sideOf(chosenType) : pickedCategory;
  /** A field the contract type makes required (Settings > Field rules) is not marked optional. */
  const ruleRequired = (field: string) => (typeRules?.required as string[] | undefined)?.includes(field) ?? false;
  const extraFields = fieldsForType(config.customFields, draft.typeId, draft.departmentId);
  const groupId = useId();

  const refs = (list: { id: string; name: string }[]) => list.map((x) => ({ value: x.id, label: x.name }));

  /** Label tag and accept button for a field that carries an AI suggestion. */
  const ai = (field: DraftField, label: string): FieldMarks => {
    const marks = suggestionMarks(field, label);
    // December 2026: a value outside the DAFA standard is marked beside its field as well.
    if (!standard.items.some((d) => isOutside(d) && d.field && formFieldOf(d.field) === field)) return marks;
    return {
      ...marks,
      tag: (
        <>
          {marks.tag}
          <Pill tone="amber" small>
            Outside standard
          </Pill>
        </>
      ),
    };
  };
  const suggestionMarks = (field: DraftField, label: string): FieldMarks => {
    if (locked(field)) {
      return {
        suggested: false,
        tag: (
          <Pill tone="gray" small>
            Locked
          </Pill>
        ),
      };
    }
    if (!suggestions) return { suggested: false };
    const note = suggestions.notes?.[field];
    if (suggestions.pending.has(field) && note) {
      return {
        suggested: true,
        note,
        tag: (
          <Pill tone="amber" small>
            Check
          </Pill>
        ),
        after: <Button iconOnly icon="check" aria-label={`Accept suggestion for ${label}`} onClick={() => suggestions.onAccept(field)} />,
      };
    }
    if (suggestions.pending.has(field)) {
      return {
        suggested: true,
        tag: (
          <Pill tone="blue" small>
            Suggested
          </Pill>
        ),
        after: <Button iconOnly icon="check" aria-label={`Accept suggestion for ${label}`} onClick={() => suggestions.onAccept(field)} />,
      };
    }
    if (suggestions.accepted.has(field)) {
      return {
        suggested: false,
        tag: (
          <Pill tone="green" small>
            Accepted
          </Pill>
        ),
      };
    }
    return { suggested: false };
  };

  const text = (field: 'title' | 'noticePeriodDays' | 'renewalMonths' | 'annualValue' | 'totalValue' | 'paymentTerms' | 'priceAdjustment' | 'governingLaw' | 'liabilityCap' | 'liabilityCapMonths' | 'exclusivity', label: string, opts: { optional?: boolean; hint?: string; help?: string; numeric?: boolean; amount?: boolean; full?: boolean; placeholder?: string } = {}) => {
    const s = ai(field, label);
    return (
      <Field label={label} optional={opts.optional && !ruleRequired(field)} error={errors[field]} hint={s.note ?? opts.hint} help={opts.help} tag={s.tag} after={s.after} className={opts.full ? 'form-grid__full' : undefined}>
        {(p) =>
          opts.amount ? (
            <NumberInput {...p} suggested={s.suggested} disabled={locked(field)} placeholder={opts.placeholder} value={toCanonical(draft[field])} onValueChange={(v) => onChange(field, v)} />
          ) : (
            <TextInput {...p} suggested={s.suggested} disabled={locked(field)} inputMode={opts.numeric ? 'decimal' : undefined} placeholder={opts.placeholder} value={draft[field] ?? ''} onChange={(e) => onChange(field, e.target.value)} />
          )
        }
      </Field>
    );
  };

  const select = (field: 'typeId' | 'entityId' | 'departmentId' | 'ownerId' | 'delegateId' | 'responsibleId' | 'currency', label: string, options: { value: string; label: string }[], opts: { optional?: boolean; placeholder?: string } = {}) => {
    const s = ai(field, label);
    return (
      <Field label={label} optional={opts.optional && !ruleRequired(field)} error={errors[field]} tag={s.tag} after={s.after}>
        {(p) => <Select {...p} suggested={s.suggested} disabled={locked(field)} value={draft[field]} onChange={(e) => onChange(field, e.target.value)} options={options} placeholder={opts.placeholder ?? (opts.optional ? 'None' : 'Choose')} />}
      </Field>
    );
  };

  /**
   * Payment terms (December 2026): a choice from the master data an administrator keeps in Settings.
   * A value that is not in the list (an older contract, an import or a document suggestion) stays
   * selectable, so editing never loses it. Without a list the field is free text, as before.
   */
  const paymentTermsField = () => {
    const terms = lookups.paymentTerms ?? [];
    if (terms.length === 0) return text('paymentTerms', 'Payment terms', { optional: true, placeholder: '60 days net', help: MORE_TERMS_HELP.paymentTerms });
    const s = ai('paymentTerms', 'Payment terms');
    const current = draft.paymentTerms.trim();
    const known = terms.some((t) => t.name.toLowerCase() === current.toLowerCase());
    const options = [
      ...terms.map((t) => ({ value: t.name, label: t.code ? `${t.name} (${t.code})` : t.name })),
      ...(current && !known ? [{ value: draft.paymentTerms, label: `${current} (not in the list)` }] : []),
    ];
    const value = known ? (terms.find((t) => t.name.toLowerCase() === current.toLowerCase())?.name ?? '') : draft.paymentTerms;
    return (
      <Field label="Payment terms" optional={!ruleRequired('paymentTerms')} error={errors.paymentTerms} help={MORE_TERMS_HELP.paymentTerms} tag={s.tag} after={s.after}>
        {(p) => <Select {...p} suggested={s.suggested} disabled={locked('paymentTerms')} value={value} onChange={(e) => onChange('paymentTerms', e.target.value)} options={options} placeholder="None" />}
      </Field>
    );
  };

  /** Person type-ahead (owner item C): type part of a name and click a match. */
  const person = (field: 'ownerId' | 'delegateId' | 'responsibleId', label: string, opts: { optional?: boolean; filter?: (u: LookupUser) => boolean } = {}) => {
    const s = ai(field, label);
    return (
      <Field label={label} optional={opts.optional && !ruleRequired(field)} error={errors[field]} tag={s.tag} after={s.after}>
        {(p) => <PersonPicker {...p} suggested={s.suggested} disabled={locked(field)} value={draft[field] || null} filter={opts.filter} clearLabel={`Clear ${label.toLowerCase()}`} onChange={(id) => onChange(field, id ?? '')} />}
      </Field>
    );
  };

  const date = (field: 'startDate' | 'endDate' | 'priceAdjustmentDate', label: string, given: { optional?: boolean; disabled?: boolean; hint?: string; help?: string } = {}) => {
    const s = ai(field, label);
    // A locked date keeps showing its value; an open-ended end date is disabled and empty.
    const isLocked = locked(field);
    const opts = given;
    return (
      <Field label={label} optional={opts.optional} error={errors[field]} hint={(!opts.disabled && s.note) || opts.hint} help={opts.help} tag={s.tag} after={opts.disabled ? undefined : s.after}>
        {(p) => <TextInput {...p} type="date" suggested={s.suggested && !opts.disabled} disabled={opts.disabled || isLocked} value={opts.disabled ? '' : draft[field]} onChange={(e) => onChange(field, e.target.value)} />}
      </Field>
    );
  };

  const yesNo = (field: 'autoRenew' | 'changeOfControl', label: string, hint?: string) => {
    const s = ai(field, label);
    const errorId = `${groupId}-${field}-error`;
    return (
      <div className="field">
        <div className="field__top">
          <span className="field__label" id={`${groupId}-${field}`}>
            {label}
          </span>
          {s.tag}
        </div>
        <fieldset className="field__row" disabled={locked(field)} style={{ border: 0, padding: 0, margin: 0, minWidth: 0 }}>
          <Segmented mode="radio" block ariaLabel={label} options={YES_NO} value={toYesNo(draft[field])} invalid={!!errors[field]} describedBy={errors[field] ? errorId : undefined} onChange={(v) => onChange(field, v === 'yes')} />
          {s.after}
        </fieldset>
        {errors[field] ? (
          <span className="field__error" id={errorId} role="alert">
            {errors[field]}
          </span>
        ) : null}
        {hint ? <span className="field__hint">{hint}</span> : null}
      </div>
    );
  };

  const cp = ai('counterpartyName', 'Counterparty');

  return (
    <div className={`form-grid${flat ? ' form-grid--flat' : ''}`}>
      <h2 className="form-section">Document</h2>
      {text('title', 'Title', { full: true, placeholder: 'For example: Freight framework – Nordics' })}
      <Field
        label="Counterparty"
        error={errors.counterpartyName ?? errors.supplierId}
        tag={cp.tag}
        after={cp.after}
        hint={
          !draft.supplierId && storedCounterparty
            ? locked('counterpartyName')
              ? `“${storedCounterparty}” is kept as it is. It is not linked to the counterparty list; an administrator can link it.`
              : `“${storedCounterparty}” is not linked to the counterparty list. Pick it from the list${config.canCreateCounterparty ? ' or create it' : ''}, or leave this as it is to keep the name.`
            : locked('counterpartyName')
              ? undefined
              : !draft.supplierId && draft.counterpartyName
                ? `“${draft.counterpartyName}” is not chosen yet: pick it from the list${config.canCreateCounterparty ? ' or create it' : ''}.`
                : 'Type part of the name and pick the counterparty from the list.'
        }
      >
        {(p) => (
          <CounterpartyPicker
            {...p}
            suggested={cp.suggested}
            disabled={locked('counterpartyName')}
            value={{ supplierId: draft.supplierId, name: draft.counterpartyName }}
            onChange={(v) => onPatch({ supplierId: v.supplierId, counterpartyName: v.name })}
          />
        )}
      </Field>
      <Field label={CATEGORY_NAME} optional hint={category ? SIDE_HINT[category as keyof typeof SIDE_HINT] : 'Narrows the contract types to choose from.'}>
        {(p) => (
          <Select
            {...p}
            disabled={locked('typeId')}
            value={category}
            placeholder="All categories"
            options={SIDE_OPTIONS}
            onChange={(e) => {
              const next = e.target.value;
              setPickedCategory(next);
              // A type outside the new category is cleared, so the type always matches the category.
              if (chosenType && next && sideOf(chosenType) !== next) onPatch({ typeId: '' });
            }}
          />
        )}
      </Field>
      <Field label="Document type" error={errors.typeId} tag={ai('typeId', 'Document type').tag} after={ai('typeId', 'Document type').after}>
        {(p) => (
          <Select
            {...p}
            suggested={ai('typeId', 'Document type').suggested}
            disabled={locked('typeId')}
            value={draft.typeId}
            placeholder="Choose"
            options={refs(typesInCategories(lookups.contractTypes, category).filter((t) => t.isActive !== false || t.id === draft.typeId))}
            onChange={(e) => {
              const typeId = e.target.value;
              const patch: Partial<ContractDraft> = { typeId };
              // Defaults for the type fill only fields the user has not filled in.
              const d = applyTypeDefaults ? rulesForType(config.fieldRules, typeId)?.defaults : undefined;
              if (d) {
                if (d.currency && (draft.currency === 'DKK' || !draft.currency)) patch.currency = d.currency;
                if (d.noticePeriodDays !== null && !draft.noticePeriodDays) patch.noticePeriodDays = String(d.noticePeriodDays);
                if (d.reminderRecipient && draft.reminderRecipient === 'Owner') patch.reminderRecipient = d.reminderRecipient;
                if (d.autoRenew !== null && draft.autoRenew === null) patch.autoRenew = d.autoRenew;
                if (d.renewalMonths !== null && !draft.renewalMonths) patch.renewalMonths = String(d.renewalMonths);
              }
              onPatch(patch);
            }}
          />
        )}
      </Field>
      {select('entityId', 'Legal entity', refs(lookups.entities.filter((x) => x.isActive !== false || x.id === draft.entityId)))}
      {select('departmentId', 'Department', refs(lookups.departments.filter((x) => x.isActive !== false || x.id === draft.departmentId)))}

      <h2 className="form-section">People</h2>
      {person('ownerId', 'Owner', { filter: (u) => !u.roles || u.roles.includes('ContractOwner') || u.roles.includes('Admin') })}
      {person('delegateId', 'Delegate', { optional: true })}
      {person('responsibleId', 'Responsible', { optional: true })}
      <Field label="Reminders go to" error={errors.reminderRecipient} hint={`${listDays(reminderSettings.noticeDays)} days before the notice deadline.`}>
        {(p) => (
          <Select
            {...p}
            value={draft.reminderRecipient}
            onChange={(e) => onChange('reminderRecipient', e.target.value as ContractDraft['reminderRecipient'])}
            options={[
              { value: 'Owner', label: 'Owner' },
              { value: 'Delegate', label: 'Delegate' },
              { value: 'Responsible', label: 'Responsible' },
            ]}
          />
        )}
      </Field>

      <h2 className="form-section">Term and renewal</h2>
      {date('startDate', 'Start date')}
      <div className="stack" style={{ gap: 8 }}>
        {date('endDate', 'End date', { disabled: draft.openEnded })}
        <label className="check">
          <input type="checkbox" checked={draft.openEnded} disabled={locked('openEnded') || locked('endDate')} onChange={(e) => onChange('openEnded', e.target.checked)} />
          Open-ended (no end date)
        </label>
      </div>
      {text('noticePeriodDays', 'Notice period (days)', { numeric: true, hint: 'Enter 0 if there is none. 3 months is about 90 days.' })}
      {/* The renewal period sits under the toggle, so the section keeps an even number of cells. */}
      <div className="stack" style={{ gap: 12 }}>
        {yesNo('autoRenew', 'Renews automatically')}
        {draft.autoRenew ? text('renewalMonths', 'Renewal period (months)', { numeric: true }) : null}
      </div>

      <h2 className="form-section">Value</h2>
      {select('currency', 'Currency', [
        ...lookups.currencies.map((c) => ({ value: c, label: c })),
        // A suggested or stored currency that is not in the list stays visible, so it is not silently replaced.
        ...(draft.currency && !lookups.currencies.some((c) => c.toUpperCase() === draft.currency.toUpperCase()) ? [{ value: draft.currency, label: `${draft.currency} (not in the list)` }] : []),
      ])}
      {text('annualValue', 'Annual value', { amount: true, hint: 'Annual or total value is required. Enter 0 if there is none.' })}
      {text('totalValue', 'Total value', { amount: true, optional: true, hint: 'Decides the approval route when filled in.' })}
      {yesNo('changeOfControl', 'Change-of-control clause', 'Can the counterparty terminate or change terms if DAFA changes owner?')}

      <h2 className="form-section">More terms</h2>
      {paymentTermsField()}
      {text('governingLaw', 'Governing law', { optional: true, placeholder: 'Danish law', help: MORE_TERMS_HELP.governingLaw })}
      {text('priceAdjustment', 'Price adjustment', { optional: true, placeholder: 'Annual, index-linked', help: MORE_TERMS_HELP.priceAdjustment })}
      {date('priceAdjustmentDate', 'Next price adjustment', { optional: true, help: MORE_TERMS_HELP.priceAdjustmentDate })}
      {text('liabilityCap', 'Liability cap', { optional: true, placeholder: '12 months of fees', help: MORE_TERMS_HELP.liabilityCap })}
      {text('liabilityCapMonths', 'Liability cap (months of fees)', { optional: true, numeric: true, placeholder: '12', help: MORE_TERMS_HELP.liabilityCapMonths })}
      {text('exclusivity', 'Exclusivity', { optional: true, placeholder: 'None', help: MORE_TERMS_HELP.exclusivity })}
      <Field label="Summary" optional={!ruleRequired('summary')} error={errors.summary} className="form-grid__full" hint="A few sentences on what the contract is about." help={MORE_TERMS_HELP.summary}>
        {(p) => <Textarea {...p} rows={3} value={draft.summary} onChange={(e) => onChange('summary', e.target.value)} />}
      </Field>

      {extraFields.length > 0 ? (
        <>
          <h2 className="form-section">Additional details</h2>
          {extraFields.map((def) => (
            <CustomFieldInput key={def.id} def={def} value={draft.customFields[def.key]} error={errors[`customFields.${def.key}`]} currency={draft.currency || 'DKK'} onChange={(v) => onPatch({ customFields: { ...draft.customFields, [def.key]: v } })} />
          ))}
        </>
      ) : null}
      {checkStandard ? (
        <>
          <h2 className="form-section">DAFA standard</h2>
          <div className="form-grid__full">
            <StandardFlags items={standard.items} loading={standard.loading} hasType={!!draft.typeId} reasons={draft.deviationReasons ?? {}} errors={errors} onReason={(field, reason) => onPatch({ deviationReasons: { ...draft.deviationReasons, [field]: reason } })} />
          </div>
        </>
      ) : null}
      {showTags && config.tags.length > 0 ? (
        <div className="form-grid__full">
          <TagPicker tags={config.tags} value={draft.tagIds} onChange={(tagIds) => onPatch({ tagIds })} />
        </div>
      ) : null}
    </div>
  );
}
