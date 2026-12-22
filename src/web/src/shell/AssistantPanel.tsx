import { useEffect, useId, useRef, useState, type FormEvent, type KeyboardEvent as ReactKeyboardEvent } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from 'react-router-dom';
import { useApi, useMe } from '../app/context';
import type { AssistantChatMessage, AssistantCitation } from '../api/assistant';
import { ASSISTANT_TEST_PROVIDER } from '../api/assistant';
import { Button, Icon, Pill } from '../components';
import { errorMessage } from '../lib/errors';
import { sessionStore } from '../lib/storage';

interface Turn extends AssistantChatMessage {
  citations?: AssistantCitation[];
  error?: boolean;
}

const ASSISTANT_EXAMPLES = [
  'Which contracts have a notice deadline in the next 90 days?',
  'Which obligations are overdue?',
  'What is waiting for my approval?',
  'What is our annual supplier spend by legal entity?',
  'Which contracts have a liability clause?',
];

/** Earlier turns sent with each question (the server keeps the last 12). */
const HISTORY = 12;
const storageKey = (userId: string) => `dafa.assistant.chat.${userId}`;

function load(userId: string): Turn[] {
  try {
    const raw = sessionStore.get(storageKey(userId));
    const parsed: unknown = raw ? JSON.parse(raw) : [];
    return Array.isArray(parsed) ? (parsed as Turn[]).filter((t) => t && (t.role === 'user' || t.role === 'assistant') && typeof t.content === 'string') : [];
  } catch {
    return [];
  }
}

/** Plain text with "- " lines shown as a list. */
function AnswerText({ text }: { text: string }) {
  const blocks: { list: boolean; lines: string[] }[] = [];
  for (const line of text.split('\n')) {
    const list = /^\s*[-•]\s+/.test(line);
    const clean = list ? line.replace(/^\s*[-•]\s+/, '') : line;
    const last = blocks[blocks.length - 1];
    if (last && last.list === list) last.lines.push(clean);
    else blocks.push({ list, lines: [clean] });
  }
  return (
    <>
      {blocks.map((b, i) =>
        b.list ? (
          <ul key={i} className="assistant__list">
            {b.lines.map((l, j) => (
              <li key={j}>{l}</li>
            ))}
          </ul>
        ) : (
          b.lines.filter((l) => l.trim()).map((l, j) => <p key={`${i}-${j}`}>{l}</p>)
        ),
      )}
    </>
  );
}

/** The contracts an answer used: the first five, the rest on request. */
function Sources({ citations, onOpen }: { citations: AssistantCitation[]; onOpen: () => void }) {
  const [all, setAll] = useState(false);
  const shown = all ? citations : citations.slice(0, 5);
  return (
    <div className="assistant__sources">
      <span className="caption">Sources</span>
      <ul>
        {shown.map((c) => (
          <li key={c.contractId}>
            <Link to={`/contracts/${c.contractId}`} onClick={onOpen}>
              {c.contractNo}
            </Link>{' '}
            <span className="secondary">
              {c.title}
              {c.counterparty && !c.title.toLowerCase().includes(c.counterparty.toLowerCase()) ? ` · ${c.counterparty}` : ''}
            </span>
          </li>
        ))}
      </ul>
      {citations.length > shown.length ? (
        <button type="button" className="link-btn" onClick={() => setAll(true)}>
          Show {citations.length - shown.length} more
        </button>
      ) : null}
    </div>
  );
}

/**
 * AI assistant (December 2026), phase 1: a chat panel beside the page for questions on the register
 * data. Read-only; every answer links to the contracts it used, each one the user can open.
 * The conversation lives in this browser tab only.
 */
export function AssistantPanel() {
  const api = useApi();
  const me = useMe();
  const client = useQueryClient();
  const panelId = useId();
  const [open, setOpen] = useState(false);
  const [turns, setTurns] = useState<Turn[]>(() => load(me.id));
  const [draft, setDraft] = useState('');
  const listRef = useRef<HTMLDivElement>(null);
  const inputRef = useRef<HTMLTextAreaElement>(null);
  const status = useQuery({ queryKey: ['assistant', 'status', me.id], queryFn: () => api.getAssistantStatus(), retry: false, staleTime: 60_000 });

  useEffect(() => setTurns(load(me.id)), [me.id]);
  useEffect(() => {
    sessionStore.set(storageKey(me.id), JSON.stringify(turns.slice(-40)));
  }, [turns, me.id]);
  useEffect(() => {
    if (open) listRef.current?.scrollTo?.({ top: listRef.current.scrollHeight });
  }, [turns, open]);
  useEffect(() => {
    if (!open) return;
    inputRef.current?.focus();
    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'Escape') setOpen(false);
    };
    document.addEventListener('keydown', onKey);
    return () => document.removeEventListener('keydown', onKey);
  }, [open]);

  const ask = useMutation({
    mutationFn: (messages: AssistantChatMessage[]) => api.askAssistant(messages),
    onSuccess: (answer) => {
      setTurns((t) => [...t, { role: 'assistant', content: answer.answer, citations: answer.citations }]);
      client.setQueryData(['assistant', 'status', me.id], (s: typeof status.data) => (s ? { ...s, remainingToday: answer.remainingToday } : s));
    },
    onError: (e) => {
      setTurns((t) => [...t, { role: 'assistant', content: errorMessage(e, 'The assistant could not answer right now. Try again in a minute.'), error: true }]);
      void client.invalidateQueries({ queryKey: ['assistant', 'status', me.id] });
    },
  });

  const s = status.data;
  if (!s || !s.enabled || !s.allowed) return null;
  const testMode = s.provider === ASSISTANT_TEST_PROVIDER;
  const limitReached = s.remainingToday === 0;

  const send = (question: string) => {
    const text = question.trim();
    if (!text || ask.isPending || limitReached) return;
    const next: Turn[] = [...turns, { role: 'user', content: text }];
    setTurns(next);
    setDraft('');
    ask.mutate(next.filter((t) => !t.error).slice(-HISTORY).map(({ role, content }) => ({ role, content })));
  };
  const onSubmit = (e: FormEvent) => {
    e.preventDefault();
    send(draft);
  };
  const onKeyDown = (e: ReactKeyboardEvent<HTMLTextAreaElement>) => {
    if (e.key === 'Enter' && !e.shiftKey) {
      e.preventDefault();
      send(draft);
    }
  };

  return (
    <div className="assistant">
      <button type="button" className="bell__btn" aria-expanded={open} aria-controls={panelId} aria-label="AI assistant" title="Ask the AI assistant" onClick={() => setOpen((o) => !o)}>
        <Icon name="chat" size={20} stroke={1.9} />
      </button>
      {open ? (
        <section className="assistant__panel" id={panelId} role="dialog" aria-label="AI assistant">
          <header className="assistant__head">
            <h2 className="card-title">AI assistant</h2>
            {testMode ? (
              <span title="Test mode: answers come from simple rules, not an AI model.">
                <Pill tone="amber" small>
                  Test mode
                </Pill>
              </span>
            ) : null}
            <div className="spacer" />
            {turns.length ? (
              <button type="button" className="link-btn" onClick={() => setTurns([])} disabled={ask.isPending}>
                New chat
              </button>
            ) : null}
            <Button variant="ghost" size="sm" iconOnly icon="x" aria-label="Close the assistant" onClick={() => setOpen(false)} />
          </header>

          <div className="assistant__messages" ref={listRef} aria-live="polite">
            {turns.length === 0 ? (
              <div className="assistant__intro">
                <p className="secondary">Ask about deadlines, renewals, obligations, approvals, contract values and what the documents say. Answers come only from documents you can open.</p>
                <ul className="assistant__examples" aria-label="Example questions">
                  {ASSISTANT_EXAMPLES.map((q) => (
                    <li key={q}>
                      <button type="button" className="assistant__example" onClick={() => send(q)} disabled={limitReached}>
                        {q}
                      </button>
                    </li>
                  ))}
                </ul>
              </div>
            ) : (
              turns.map((t, i) => (
                <div key={i} className={`assistant__msg assistant__msg--${t.role}${t.error ? ' assistant__msg--error' : ''}`}>
                  {t.role === 'user' ? <p>{t.content}</p> : <AnswerText text={t.content} />}
                  {t.citations?.length ? <Sources citations={t.citations} onOpen={() => setOpen(false)} /> : null}
                </div>
              ))
            )}
            {ask.isPending ? (
              <div className="assistant__msg assistant__msg--assistant assistant__thinking" role="status">
                Looking in the register…
              </div>
            ) : null}
          </div>

          <form className="assistant__form" onSubmit={onSubmit}>
            <textarea
              ref={inputRef}
              className="input assistant__input"
              rows={2}
              maxLength={2000}
              placeholder={limitReached ? 'Daily limit reached. Try again tomorrow.' : 'Ask a question…'}
              aria-label="Your question"
              value={draft}
              disabled={limitReached}
              onChange={(e) => setDraft(e.target.value)}
              onKeyDown={onKeyDown}
            />
            <Button type="submit" icon="send" iconOnly aria-label="Send" disabled={!draft.trim() || limitReached} loading={ask.isPending} />
          </form>
          <p className="caption assistant__foot">
            Read-only. Check the document before you act on an answer.
            {s.remainingToday != null ? ` ${s.remainingToday} question${s.remainingToday === 1 ? '' : 's'} left today.` : ''}
          </p>
        </section>
      ) : null}
    </div>
  );
}
