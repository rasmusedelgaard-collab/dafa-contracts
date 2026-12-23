// December 2026: Settings > Tags: 24 colours, each shown as the tag it gives.
import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { describe, expect, it } from 'vitest';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { createMockApi } from '../../api/mock/mockApi';
import { USER } from '../../api/mock/seed';
import { TAG_COLORS } from '../../api/types';
import { renderWith, TODAY } from '../../test/renderApp';

function setup() {
  const api = createMockApi({ today: TODAY, userId: USER.pet });
  renderWith(api, '/settings/tags');
  return api;
}

describe('tag colours', () => {
  it('shows every colour as a tag and saves the chosen one on a new tag', async () => {
    const user = userEvent.setup();
    const api = setup();
    await user.click(await screen.findByRole('button', { name: 'Add tag' }));
    const dialog = await screen.findByRole('dialog', { name: 'Add tag' });
    expect(within(dialog).getAllByRole('radio')).toHaveLength(24);
    expect(within(dialog).getByText('Strong teal')).toHaveClass('tag--teal-strong');
    await user.type(within(dialog).getByRole('textbox', { name: 'Name' }), 'Audit 2027');
    await user.click(within(dialog).getByRole('radio', { name: 'Strong teal' }));
    expect(within(dialog).getByText('Audit 2027')).toHaveClass('tag--teal-strong');
    await user.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(api.db.tags.find((t) => t.name === 'Audit 2027')?.color).toBe('teal-strong'));
  });

  it('opens an existing tag with its colour selected', async () => {
    const user = userEvent.setup();
    setup();
    await user.click(await screen.findByRole('button', { name: 'Edit ESG review' }));
    expect(within(await screen.findByRole('dialog', { name: 'Edit tag' })).getByRole('radio', { name: 'Green' })).toBeChecked();
  });

  it('has a style for every colour, and the server accepts the same list', () => {
    const src = join(__dirname, '..', '..');
    const css = readFileSync(join(src, 'styles', 'r3.css'), 'utf8');
    expect(TAG_COLORS.filter((c) => !css.includes(`.tag--${c} {`))).toEqual([]);
    const server = readFileSync(join(src, '..', '..', 'api', 'Dafa.Contracts.Core', 'Services', 'CollaborationServices.cs'), 'utf8');
    const list = /string\[\] TagColors =\s*\{([^}]*)\}/.exec(server)?.[1] ?? '';
    expect([...list.matchAll(/"([^"]+)"/g)].map((m) => m[1])).toEqual([...TAG_COLORS]);
  });
});
