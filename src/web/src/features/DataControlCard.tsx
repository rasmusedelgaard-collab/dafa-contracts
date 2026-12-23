// Manage > Data control: one document with what differs and what is missing, and the question to its owner.
import { useId, useState } from 'react';
import { useMutation } from '@tanstack/react-query';
import type { DataControlCheck, DataControlField, DataControlFollowUp, DataControlItem } from '../api/types';
import { useApi, useInvalidateContracts } from '../app/context';
import { Button, ButtonLink, Field, Modal, Pill, Textarea, TextInput, useToast } from '../components';
import { bucketOf, gaugeOf, sentence, type Bucket } from '../lib/dataControl';
import { addDays, formatDate, todayIso } from '../lib/dates';
import { plural, type Tone } from '../lib/format';
import { fieldErrors } from '../lib/errors';

const MESSAGE_MAX = 500;
const FOLLOW_UP_DAYS = 14;
const ENDED = ['Expired', 'Terminated'];

const lowerFirst = (s: string) => s.charAt(0).toLowerCase() + s.slice(1);

/** Sign and name beside the colour, so that a bucket never depends on colour alone. */
const MARK: Record<Bucket, string> = { high: '!', medium: '!', gap: '?', within: '✓' };

function TermPill({ check, label }: { check: DataControlCheck; label: string }) {
  const bucket = bucketOf(check);
  return (
    <span className={`dc-pill dc-pill--${bucket}`}>
      <span aria-hidden="true">{MARK[bucket]}</span> {label}
      <span className="sr-only">: {check.result === 'Outside' ? `${check.severity.toLowerCase()} deviation` : 'not stated or unclear'}</span>
    </span>
  );
}

/** The registered number on a scale with the range that the standard allows. */
function Gauge({ check, field }: { check: DataControlCheck; field: DataControlField | undefined }) {
  const g = gaugeOf(check);
  if (!g) return null;
  const unit = field?.unit.split(' ')[0] ?? '';
  return (
    <div className={`dc-gauge dc-gauge--${bucketOf(check)}`} role="img" aria-label={`Registered: ${check.value}. Standard: ${check.standard}`}>
      <span className="dc-gauge__track" />
      <span className="dc-gauge__zone" style={{ left: `${g.from}%`, width: `${g.to - g.from}%` }} />
      <span className="dc-gauge__limit" style={{ left: `clamp(24px, ${g.at}%, calc(100% - 24px))` }}>
        Standard {g.limit}
      </span>
      <span className="dc-gauge__value" style={{ left: `clamp(12px, ${g.value}%, calc(100% - 12px))` }}>
        {check.number} {unit}
      </span>
      <span className="dc-gauge__dot" style={{ left: `${g.value}%` }} />
    </div>
  );
}

function Then({ check }: { check: DataControlCheck }) {
  const then = check.atSubmission;
  if (!then) return null;
  const parts = [
    then.result === 'Within' ? 'within the standard' : then.result === 'Outside' ? 'outside the standard' : 'not stated or unclear',
    then.value !== check.value ? `value then: ${then.value || 'not stated'}` : null,
    then.standard !== check.standard ? `standard then: ${lowerFirst(then.standard)}` : null,
  ].filter(Boolean);
  return <p className="caption">When submitted: {parts.join(', ')}</p>;
}

function Term({ check, field }: { check: DataControlCheck; field: DataControlField | undefined }) {
  const bucket = bucketOf(check);
  const gauge = gaugeOf(check);
  return (
    <li className="dc-term">
      <div className="dc-term__text">
        <p className="dc-term__say">
          {field?.label ?? check.field}: {sentence(check, field)}
          {check.result === 'Outside' ? <Pill small tone={check.severity === 'High' ? 'red' : check.severity === 'Medium' ? 'amber' : 'blue'}>{check.severity}</Pill> : null}
        </p>
        {gauge ? <p className="caption">Standard: {lowerFirst(check.standard)}</p> : null}
        {check.reason ? <p className="dc-term__reason">Reason given: {check.reason}</p> : null}
        <Then check={check} />
      </div>
      {gauge ? (
        <Gauge check={check} field={field} />
      ) : (
        <dl className="dc-pair">
          <div className={`dc-pair__box dc-pair__box--${bucket}`}>
            <dt>Registered</dt>
            <dd>{check.value || 'Not stated'}</dd>
          </div>
          <div className="dc-pair__box dc-pair__box--within">
            <dt>Standard</dt>
            <dd>{check.standard}</dd>
          </div>
        </dl>
      )}
    </li>
  );
}

function followUpPill(f: DataControlFollowUp): { tone: Tone; text: string } {
  if (f.done) return { tone: 'green', text: 'Followed up' };
  return f.overdue ? { tone: 'red', text: 'Follow-up overdue' } : { tone: 'blue', text: `Follow-up due ${formatDate(f.dueDate)}` };
}

function followUpText(f: DataControlFollowUp): string {
  if (!f.done) return `${f.responsibleName} was asked to follow up by ${formatDate(f.dueDate)}.`;
  return `${f.responsibleName} followed up${f.doneAt ? ` on ${formatDate(f.doneAt.slice(0, 10))}` : ''}${f.note ? `: ${f.note}` : ', without a note.'}`;
}

export function DataControlCard({ item, fields, open, onToggle, onAsk }: { item: DataControlItem; fields: DataControlField[]; open: boolean; onToggle: () => void; onAsk: () => void }) {
  const id = useId();
  const fieldOf = (c: DataControlCheck) => fields.find((f) => f.key === c.field);
  const flagged = item.checks.filter((c) => c.result !== 'Within');
  const within = item.checks.filter((c) => c.result === 'Within');
  const f = item.followUp;
  const pill = f ? followUpPill(f) : null;
  const canAsk = flagged.length > 0 && !ENDED.includes(item.status) && !!item.ownerName && (!f || f.done);
  return (
    <li className="card dc-doc">
      <h3>
        <button type="button" className="dc-doc__head" aria-expanded={open} aria-controls={open ? id : undefined} onClick={onToggle}>
          <span className="dc-doc__name">
            <span className="dc-doc__title">{item.title}</span>
            <span className="dc-doc__meta">
              {item.counterparty} · {item.entityName} · {item.ownerName || 'No owner'}
            </span>
          </span>
          <span className="dc-doc__pills">
            {pill ? <Pill tone={pill.tone}>{pill.text}</Pill> : null}
            {flagged.map((c) => (
              <TermPill key={c.field} check={c} label={fieldOf(c)?.label ?? c.field} />
            ))}
            {within.length ? <span className="dc-pill dc-pill--within"><span aria-hidden="true">✓</span> {within.length} within</span> : null}
            {item.checks.length === 0 ? <Pill tone="gray">No standard set</Pill> : null}
          </span>
        </button>
      </h3>
      {open ? (
        <div className="dc-doc__body" id={id}>
          {flagged.length ? (
            <ul className="dc-terms">
              {flagged.map((c) => (
                <Term key={c.field} check={c} field={fieldOf(c)} />
              ))}
            </ul>
          ) : null}
          {within.length ? (
            <p className="dc-doc__line">
              ✓ Within the standard: {within.map((c) => `${lowerFirst(fieldOf(c)?.label ?? c.field)} (${c.value})`).join(', ')}
            </p>
          ) : null}
          {item.checks.length === 0 ? <p className="dc-doc__line">No DAFA standard is set for this kind of document.</p> : null}
          {item.missingData.length ? <p className="dc-doc__line">Missing in the register: {item.missingData.join(', ').toLowerCase()}</p> : null}
          {f ? <p className="banner tone-blue">{followUpText(f)}</p> : null}
          <div className="dc-doc__actions">
            {canAsk ? <Button onClick={onAsk}>Ask {item.ownerName} to follow up</Button> : null}
            <ButtonLink variant="secondary" to={`/contracts/${item.id}`}>
              Open document
            </ButtonLink>
          </div>
        </div>
      ) : null}
    </li>
  );
}

/** A task for the owner with a due date, and an optional message. */
export function AskOwnerDialog({ item, fields, onClose }: { item: DataControlItem; fields: DataControlField[]; onClose: () => void }) {
  const api = useApi();
  const toast = useToast();
  const invalidate = useInvalidateContracts();
  const today = todayIso();
  const [due, setDue] = useState(addDays(today, FOLLOW_UP_DAYS));
  const [message, setMessage] = useState('');
  const [tried, setTried] = useState(false);
  const flagged = item.checks.filter((c) => c.result !== 'Within');
  const send = useMutation({
    mutationFn: () => api.admin.askOwnerToFollowUp(item.id, { dueDate: due, message: message.trim() || undefined }),
    onSuccess: async () => {
      await invalidate();
      toast.show(`${item.ownerName} has been asked to follow up`);
      onClose();
    },
    onError: (e) => toast.error(e),
  });
  const dueError = !due ? 'Choose a date' : due < today ? 'Choose today or later' : undefined;
  return (
    <Modal
      title={`Ask ${item.ownerName} to follow up`}
      subtitle={item.title}
      onClose={onClose}
      onSubmit={() => {
        setTried(true);
        if (!dueError) send.mutate();
      }}
      footer={
        <>
          <Button variant="secondary" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" loading={send.isPending}>
            Send request
          </Button>
        </>
      }
    >
      <div className="stack" style={{ gap: 6 }}>
        <p>
          {plural(flagged.length, 'term')} to follow up:
        </p>
        <ul className="dc-ask">
          {flagged.map((c) => {
            const field = fields.find((f) => f.key === c.field);
            return (
              <li key={c.field}>
                <strong>{field?.label ?? c.field}</strong>: {sentence(c, field)}
              </li>
            );
          })}
        </ul>
      </div>
      <Field label="Due date" error={(tried ? dueError : undefined) ?? fieldErrors(send.error).dueDate}>
        {(p) => <TextInput {...p} type="date" min={today} value={due} onChange={(e) => setDue(e.target.value)} />}
      </Field>
      <Field label="Message" optional>
        {(p) => <Textarea {...p} rows={3} maxLength={MESSAGE_MAX} value={message} onChange={(e) => setMessage(e.target.value)} placeholder="For example: Please raise this at the next renewal" />}
      </Field>
      <p className="caption">The owner gets a task on the document and a notification. Everyone who can open the document can read the task.</p>
    </Modal>
  );
}
