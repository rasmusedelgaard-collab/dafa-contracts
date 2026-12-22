// Settings > AI assistant (December 2026): on/off, daily question limit per user, roles that get it.
import { useEffect, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { qk, useApi } from '../../app/context';
import type { AssistantSettings } from '../../api/assistant';
import type { Role } from '../../api/types';
import { Button, Card, ErrorState, Field, NumberValueInput, SkeletonRows, useToast } from '../../components';
import { SectionHead } from './common';
import { problemErrors } from './Reference';

const ROLES: { value: Role; label: string }[] = [
  { value: 'Reader', label: 'Reader' },
  { value: 'ContractOwner', label: 'Document owner' },
  { value: 'Approver', label: 'Approver' },
  { value: 'Admin', label: 'Administrator' },
];

export function AssistantAdmin() {
  const api = useApi();
  const client = useQueryClient();
  const toast = useToast();
  const q = useQuery({ queryKey: qk.admin('assistant'), queryFn: () => api.admin.getAssistantSettings() });
  const [s, setS] = useState<AssistantSettings | null>(null);
  const [errors, setErrors] = useState<Record<string, string>>({});
  useEffect(() => {
    if (q.data && !s) setS(q.data);
  }, [q.data, s]);
  const save = useMutation({
    mutationFn: (x: AssistantSettings) => api.admin.updateAssistantSettings(x),
    onSuccess: async (x) => {
      setS(x);
      setErrors({});
      await client.invalidateQueries({ queryKey: ['assistant'] });
      toast.show('AI assistant settings saved');
    },
    onError: (e) => {
      setErrors(problemErrors(e));
      toast.error(e);
    },
  });
  if (!s) return q.isError ? <ErrorState text="The AI assistant settings could not be loaded." onRetry={() => void q.refetch()} /> : <SkeletonRows rows={4} />;
  const toggleRole = (role: Role, on: boolean) => setS({ ...s, roles: on ? [...s.roles, role] : s.roles.filter((r) => r !== role) });
  return (
    <>
      <SectionHead
        title="AI assistant"
        text="A chat panel in the top bar that answers questions on the register: deadlines, renewals, obligations, approvals and values. It only reads, and only from documents the user can open. Every question is in the audit log."
        action={<Button loading={save.isPending} onClick={() => save.mutate(s)}>Save changes</Button>}
      />
      <div className="settings-grid">
        <Card pad className="stack" style={{ gap: 14 }}>
          <h3 className="card-title">Availability</h3>
          <label className="check">
            <input type="checkbox" checked={s.enabled} onChange={(e) => setS({ ...s, enabled: e.target.checked })} />
            Show the AI assistant
          </label>
          <fieldset className="stack" style={{ gap: 8, border: 0, padding: 0, margin: 0 }}>
            <legend className="field__label">For these roles</legend>
            {ROLES.map((r) => (
              <label key={r.value} className="check">
                <input type="checkbox" checked={s.roles.includes(r.value)} onChange={(e) => toggleRole(r.value, e.target.checked)} />
                {r.label}
              </label>
            ))}
          </fieldset>
        </Card>
        <Card pad className="stack" style={{ gap: 14 }}>
          <h3 className="card-title">Usage</h3>
          <Field label="Questions per user per day" error={errors.dailyQuestionLimit} hint="0 means no limit. The limit keeps the AI service's cost predictable; it resets at midnight (UTC).">
            {(p) => <NumberValueInput {...p} decimals={0} value={s.dailyQuestionLimit} onNumberChange={(n) => setS({ ...s, dailyQuestionLimit: n ?? 0 })} />}
          </Field>
        </Card>
      </div>
    </>
  );
}
