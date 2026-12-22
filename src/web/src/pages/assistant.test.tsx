// December 2026: the AI assistant (phase 1) in the mock API, the top-bar panel and Settings > AI assistant.
import { describe, expect, it } from 'vitest';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { ApiError } from '../api/api';
import { routeQuestion, searchTerms } from '../api/mock/assistant';
import { createMockApi } from '../api/mock/mockApi';
import { USER } from '../api/mock/seed';
import { renderApp, router } from '../test/renderApp';

const TODAY = '2026-11-22';
const ask = (question: string) => [{ role: 'user' as const, content: question }];

describe('AI assistant in the mock API', () => {
  it('cites only contracts the user can open', async () => {
    for (const userId of [USER.ras, USER.jon, USER.emm, USER.ann]) {
      const api = createMockApi({ today: TODAY, userId });
      const visible = new Set((await api.getContracts({ includeEnded: true, pageSize: 200 })).items.map((c) => c.id));
      const answer = await api.askAssistant(ask('What is our annual spend by department?'));
      expect(answer.provider).toBe('Rules');
      for (const c of answer.citations) expect(visible.has(c.contractId)).toBe(true);
    }
  });

  it('answers a notice question with the contracts due, soonest first', async () => {
    const api = createMockApi({ today: TODAY, userId: USER.ras });
    const answer = await api.askAssistant(ask('Which contracts have a notice deadline in the next 365 days?'));
    const items = (await api.getContracts({ includeEnded: true, pageSize: 200 })).items
      .filter((c) => c.noticeDeadline && c.noticeDeadline >= TODAY && c.noticeDeadline <= '2027-11-22' && c.status !== 'Expired' && c.status !== 'Terminated');
    expect(items.length).toBeGreaterThan(0);
    expect(answer.answer).toContain(`I found ${items.length} contract`);
    const first = [...items].sort((a, b) => a.noticeDeadline!.localeCompare(b.noticeDeadline!))[0]!;
    expect(answer.citations[0]?.contractId).toBe(first.id);
  });

  it('enforces the daily limit, the role list and the switch', async () => {
    const admin = createMockApi({ today: TODAY, userId: USER.pet });
    await admin.admin.updateAssistantSettings({ enabled: true, dailyQuestionLimit: 1, roles: ['Admin'] });
    const first = await admin.askAssistant(ask('Which obligations are overdue?'));
    expect(first.remainingToday).toBe(0);
    await expect(admin.askAssistant(ask('Which obligations are overdue?'))).rejects.toMatchObject({ status: 429 });

    await admin.devLogin(USER.emm);
    expect(await admin.getAssistantStatus()).toMatchObject({ enabled: true, allowed: false });
    await expect(admin.askAssistant(ask('Hello'))).rejects.toBeInstanceOf(ApiError);
    await expect(admin.admin.getAssistantSettings()).rejects.toMatchObject({ status: 403 });
  });

  it('quotes the document text of contracts the user can open', async () => {
    const api = createMockApi({ today: TODAY, userId: USER.ras });
    const answer = await api.askAssistant(ask('Which contracts have a liability clause?'));
    expect(answer.answer).toMatch(/^I found these passages \(liability\)/);
    const visible = new Set((await api.getContracts({ includeEnded: true, pageSize: 200 })).items.map((c) => c.id));
    expect(answer.citations.length).toBeGreaterThan(0);
    for (const c of answer.citations) expect(visible.has(c.contractId)).toBe(true);
    // A reader with a narrow view sees fewer (or no) sources.
    const reader = createMockApi({ today: TODAY, userId: USER.emm });
    const narrow = await reader.askAssistant(ask('Which contracts have a liability clause?'));
    expect(narrow.citations.length).toBeLessThanOrEqual(answer.citations.length);
  });

  it('routes questions like the backend rules', () => {
    expect(routeQuestion('Which contracts have a liability clause?')).toEqual({ fn: 'text', words: ['liability'], contractNo: null });
    expect(routeQuestion('Hvad står der om konventionalbod i C-2026-0003?')).toEqual({ fn: 'text', words: ['konventionalbod'], contractNo: 'C-2026-0003' });
    expect(routeQuestion('Summarise C-2026-0003')).toEqual({ fn: 'read', contractNo: 'C-2026-0003' });
    expect(searchTerms('The liability cap og ansvar')).toEqual(['liability', 'cap', 'ansvar']);
    expect(routeQuestion('Hvad venter på min godkendelse?')).toEqual({ fn: 'approvals', mine: true });
    expect(routeQuestion('Show c-2026-0012')).toEqual({ fn: 'contract', contractNo: 'C-2026-0012' });
    expect(routeQuestion('Hvilke aftaler kan vi opsige inden for 3 måneder?')).toMatchObject({ fn: 'find', notice: 90 });
    expect(routeQuestion('Contracts with Nordic Steel')).toMatchObject({ fn: 'find', counterparty: 'Nordic Steel' });
    expect(routeQuestion('What is the weather like?')).toBeNull();
  });
});

describe('AI assistant panel', () => {
  it('answers an example question with source links that open the contract', async () => {
    const user = userEvent.setup();
    renderApp('/', USER.ras);
    await user.click(await screen.findByRole('button', { name: 'AI assistant' }));
    const panel = await screen.findByRole('dialog', { name: 'AI assistant' });
    expect(within(panel).getByText('Test mode')).toBeInTheDocument();
    await user.click(within(panel).getByRole('button', { name: 'What is our annual supplier spend by legal entity?' }));
    expect(await within(panel).findByText(/annual value DKK/)).toBeInTheDocument();
    const links = within(panel).getAllByRole('link');
    expect(links.length).toBeGreaterThan(0);
    await user.click(links[0]!);
    await waitFor(() => expect(router.pathname).toMatch(/^\/contracts\//));
  });

  it('is hidden when the assistant is turned off', async () => {
    const api = createMockApi({ today: TODAY, userId: USER.pet });
    await api.admin.updateAssistantSettings({ enabled: false, dailyQuestionLimit: 50, roles: ['Admin'] });
    const { renderWith } = await import('../test/renderApp');
    renderWith(api, '/');
    await screen.findByRole('button', { name: /Notifications/ });
    expect(screen.queryByRole('button', { name: 'AI assistant' })).not.toBeInTheDocument();
  });

  it('Settings > AI assistant saves the limit and roles', async () => {
    const user = userEvent.setup();
    const api = renderApp('/settings/assistant', USER.pet);
    const limit = await screen.findByLabelText('Questions per user per day');
    await user.clear(limit);
    await user.type(limit, '10');
    await user.click(screen.getByLabelText('Reader'));
    await user.click(screen.getByRole('button', { name: 'Save changes' }));
    expect(await screen.findByText('AI assistant settings saved')).toBeInTheDocument();
    expect(await api.admin.getAssistantSettings()).toEqual({ enabled: true, dailyQuestionLimit: 10, roles: ['ContractOwner', 'Approver', 'Admin'] });
  });
});
