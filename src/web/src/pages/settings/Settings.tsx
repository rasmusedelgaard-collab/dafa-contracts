import type { ReactNode } from 'react';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import { Navigate, NavLink, useNavigate, useParams } from 'react-router-dom';
import { apiMode } from '../../api';
import { permissions, useApi, useInvalidateContracts, useMe } from '../../app/context';
import { Button, useToast } from '../../components';
import { plural } from '../../lib/format';
import { NoAccess, NotFound } from '../NotFound';
import { ApprovalRules } from './ApprovalRules';
import { ApproverRolesAdmin } from './ApproverRoles';
import { AuditLog, Outbox } from './Logs';
import { ContractTypes, Departments } from './NamedLists';
import { Counterparties } from './Counterparties';
import { CustomFields, FieldRulesAdmin } from './Fields';
import { Imports } from './Imports';
import { CurrenciesAdmin, LegalEntitiesAdmin, TagsAdmin } from './Reference';
import { PaymentTermsAdmin } from './PaymentTerms';
import { DafaStandard } from './DafaStandard';
import { SyncSources } from './Sync';
import { GeneralAdmin, JobsAdmin, NotificationsAdmin } from './System';
import { UsersAdmin } from './Users';
import { Reminders, Retention } from './Policies';
import { TeamCover } from '../../features/Cover';
import { SectionHead, SettingsGroupContext } from './common';
import { FormFieldsReference } from './FormFields';
import { ESignAdmin } from './ESign';
import { AssistantAdmin } from './Assistant';
import { AccessMappingAdmin, DepartmentLinks, StorageHealthAdmin } from './Storage';
import { TemplateCategories, Templates } from './Templates';

const SECTIONS: { id: string; label: string; group: string; render: () => ReactNode }[] = [
  { id: 'entities', label: 'Legal entities', group: 'Organization', render: () => <LegalEntitiesAdmin /> },
  { id: 'departments', label: 'Departments', group: 'Organization', render: () => (
    <>
      <Departments />
      <DepartmentLinks />
    </>
  ) },
  { id: 'access-mapping', label: 'Access mapping', group: 'Organization', render: () => <AccessMappingAdmin /> },
  { id: 'contract-types', label: 'Document types', group: 'Organization', render: () => <ContractTypes /> },
  { id: 'users', label: 'Users and access', group: 'Organization', render: () => <UsersAdmin /> },
  { id: 'currencies', label: 'Currencies', group: 'Organization', render: () => <CurrenciesAdmin /> },
  { id: 'tags', label: 'Tags', group: 'Organization', render: () => <TagsAdmin /> },
  { id: 'payment-terms', label: 'Payment terms', group: 'Data', render: () => <PaymentTermsAdmin /> },
  { id: 'counterparties', label: 'Counterparties', group: 'Data', render: () => <Counterparties /> },
  { id: 'imports', label: 'Imports', group: 'Data', render: () => <Imports /> },
  { id: 'sync', label: 'Sync sources', group: 'Data', render: () => <SyncSources /> },
  { id: 'custom-fields', label: 'Custom fields', group: 'Data', render: () => <CustomFields /> },
  { id: 'field-rules', label: 'Field rules', group: 'Data', render: () => <FieldRulesAdmin /> },
  { id: 'approval-rules', label: 'Approval rules', group: 'Rules', render: () => <ApprovalRules /> },
  { id: 'dafa-standard', label: 'DAFA standard', group: 'Rules', render: () => <DafaStandard /> },
  { id: 'approver-roles', label: 'Approver roles', group: 'Rules', render: () => <ApproverRolesAdmin /> },
  { id: 'reminders', label: 'Reminders', group: 'Rules', render: () => <Reminders /> },
  { id: 'notifications', label: 'Notifications', group: 'Rules', render: () => <NotificationsAdmin /> },
  { id: 'retention', label: 'Retention', group: 'Rules', render: () => <Retention /> },
  { id: 'templates', label: 'Templates', group: 'Rules', render: () => (
    <>
      <Templates />
      <FormFieldsReference />
    </>
  ) },
  { id: 'template-categories', label: 'Template categories', group: 'Rules', render: () => <TemplateCategories /> },
  { id: 'esign', label: 'E-signature', group: 'Rules', render: () => <ESignAdmin /> },
  { id: 'holiday-cover', label: 'Vacation cover', group: 'Rules', render: () => (
    <>
      <SectionHead title="Vacation cover" text="When someone is away, their approval steps go to a deputy for the period. People set their own cover in My settings and managers for their team; here you see and change everyone's." />
      <TeamCover />
    </>
  ) },
  { id: 'general', label: 'General', group: 'System', render: () => <GeneralAdmin /> },
  { id: 'assistant', label: 'AI assistant', group: 'System', render: () => <AssistantAdmin /> },
  { id: 'jobs', label: 'Jobs', group: 'System', render: () => <JobsAdmin /> },
  { id: 'storage', label: 'Storage health', group: 'System', render: () => <StorageHealthAdmin /> },
  { id: 'audit', label: 'Audit log', group: 'System', render: () => <AuditLog /> },
  { id: 'outbox', label: 'Notifications outbox', group: 'System', render: () => <Outbox /> },
];
const GROUPS = ['Organization', 'Data', 'Rules', 'System'];

function RunJobs() {
  const api = useApi();
  const client = useQueryClient();
  const toast = useToast();
  const invalidate = useInvalidateContracts();
  const run = useMutation({
    mutationFn: () => api.admin.runJobs(),
    onSuccess: async (r) => {
      await Promise.all([invalidate(), client.invalidateQueries({ queryKey: ['admin'] })]);
      toast.show(`Jobs run: ${plural(r.remindersCreated, 'reminder')}, ${plural(r.escalations, 'escalation')}, ${plural(r.obligationReminders, 'task and obligation reminder')}, ${plural(r.annualReviewReminders ?? 0, 'annual review reminder')}, ${plural(r.contractsExpired, 'document')} expired`);
    },
    onError: (e) => toast.error(e, 'The jobs could not be run. Try again.'),
  });
  return (
    <Button variant="secondary" icon="refresh" loading={run.isPending} onClick={() => run.mutate()} title="Reminders, escalations, task and obligation reminders and expiry normally run every hour">
      Run jobs now
    </Button>
  );
}

export function Settings() {
  const me = useMe();
  const navigate = useNavigate();
  const { section: sectionId } = useParams();
  // Admin only. The API enforces the same rule on every admin endpoint.
  if (!permissions(me).canSeeSettings) return <NoAccess title="You do not have access to Settings" text="Settings are for administrators. Ask an administrator if a department, contract type, approval rule or template needs to change." />;

  if (!sectionId) return <Navigate to="/settings/entities" replace />;
  const section = SECTIONS.find((s) => s.id === sectionId);
  if (!section) return <NotFound />;

  return (
    <div className="page rise" style={{ paddingTop: 10 }}>
      <div className="page-head">
        <div className="page-head__text">
          <h1 className="h1">Settings</h1>
          <span className="page-sub">Organization, master data, rules and system settings</span>
        </div>
        <div className="spacer" />
        <RunJobs />
      </div>

      <div className="settings">
        <nav className="settings__nav" aria-label="Settings">
          {GROUPS.map((g) => (
            <div key={g} className="settings__group">
              <span className="nav-group" id={`settings-group-${g}`}>
                {g}
              </span>
              {SECTIONS.filter((s) => s.group === g).map((s) => (
                <NavLink key={s.id} to={`/settings/${s.id}`} className="nav-link">
                  {s.label}
                </NavLink>
              ))}
            </div>
          ))}
        </nav>
        {/* Under 1000px the side list becomes one select, which is easier to reach than ten links. */}
        <div className="settings__picker">
          <span className="settings__picker-label" aria-hidden="true">
            {section.group}
          </span>
          <select className="select settings__select" aria-label="Settings section" value={section.id} onChange={(e) => navigate(`/settings/${e.target.value}`)}>
            {GROUPS.map((g) => (
              <optgroup key={g} label={g}>
                {SECTIONS.filter((s) => s.group === g).map((s) => (
                  <option key={s.id} value={s.id}>
                    {s.label}
                  </option>
                ))}
              </optgroup>
            ))}
          </select>
        </div>
        <SettingsGroupContext.Provider value={section.group}>
          <div className="settings__main" key={section.id}>
            {section.render()}
          </div>
        </SettingsGroupContext.Provider>
      </div>
      {apiMode === 'mock' ? <p className="caption">Sample data. Changes stay in the browser and reset when the page reloads.</p> : null}
    </div>
  );
}
