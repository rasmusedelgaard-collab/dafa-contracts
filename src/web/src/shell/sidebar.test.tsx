// Sidebar (Dec 2026): the app name under the logo, and a menu that expands and collapses.
import { afterEach, describe, expect, it } from 'vitest';
import { cleanup, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { USER } from '../api/mock/seed';
import { renderApp } from '../test/renderApp';

afterEach(() => localStorage.clear());

describe('Sidebar', () => {
  it('shows the app name under the logo, not "Group workspace"', async () => {
    renderApp('/', USER.ras);
    const nav = await screen.findByRole('navigation', { name: 'Main' });
    const home = within(nav).getByRole('link', { name: 'DAFADocs, home' });
    expect(home).toHaveTextContent('DAFADocs');
    expect(nav).not.toHaveTextContent(/Group workspace/i);
  });

  it('collapses to icons, keeps the links reachable by name, and remembers the state per user', async () => {
    const user = userEvent.setup();
    renderApp('/', USER.ras);
    const nav = await screen.findByRole('navigation', { name: 'Main' });
    const toggle = within(nav).getByRole('button', { name: 'Collapse menu' });
    expect(toggle).toHaveAttribute('aria-expanded', 'true');
    await user.click(toggle);
    expect(nav).toHaveClass('sidebar--collapsed');
    expect(within(nav).getByRole('button', { name: 'Expand menu' })).toHaveAttribute('aria-expanded', 'false');
    expect(within(nav).getByRole('link', { name: 'Documents' })).toHaveAttribute('title', 'Documents');

    // A new page load for the same user starts collapsed.
    cleanup();
    renderApp('/', USER.ras);
    const again = await screen.findByRole('navigation', { name: 'Main' });
    expect(again).toHaveClass('sidebar--collapsed');
    await user.click(within(again).getByRole('button', { name: 'Expand menu' }));
    expect(again).not.toHaveClass('sidebar--collapsed');
  });
});
