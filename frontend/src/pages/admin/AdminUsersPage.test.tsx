import { beforeEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { apiRequest } from '../../api/client';
import type { AdminUser } from '../../api/types';
import { AdminUsersPage } from './AdminUsersPage';

const toastMock = vi.hoisted(() => ({
  success: vi.fn(),
  error: vi.fn(),
}));

vi.mock('../../api/client', async (importOriginal) => ({
  ...(await importOriginal<typeof import('../../api/client')>()),
  apiRequest: vi.fn(),
}));

vi.mock('../../context/ToastContext', () => ({
  useToast: () => toastMock,
}));

const apiRequestMock = vi.mocked(apiRequest);

const mainAdmin: AdminUser = {
  id: 'user-main',
  firstName: 'Main',
  lastName: 'Admin',
  organizationName: null,
  displayName: 'Main Admin',
  email: 'main@example.com',
  roles: ['Admin'],
  isSuspended: false,
  isMainAdmin: true,
};

const moderator: AdminUser = {
  id: 'user-mod',
  firstName: 'Mod',
  lastName: 'User',
  organizationName: null,
  displayName: 'Mod User',
  email: 'mod@example.com',
  roles: ['Admin'],
  isSuspended: false,
  isMainAdmin: false,
};

describe('AdminUsersPage main admin protection', () => {
  beforeEach(() => {
    apiRequestMock.mockReset();
    toastMock.success.mockReset();
    toastMock.error.mockReset();
  });

  it('shows main admin badge, disables demotion for main admin only, and allows moderator demotion', async () => {
    apiRequestMock
      .mockResolvedValueOnce({
        items: [mainAdmin, moderator],
        nextCursor: null,
        hasMore: false,
      })
      .mockResolvedValueOnce({ ...moderator, roles: ['Attendee'] });

    const confirmSpy = vi.spyOn(window, 'confirm').mockReturnValue(true);
    render(
      <MemoryRouter>
        <AdminUsersPage />
      </MemoryRouter>,
    );

    expect(await screen.findByText('Main admin')).toBeInTheDocument();
    const removeButtons = screen.getAllByRole('button', { name: 'Remove admin' });
    expect(removeButtons).toHaveLength(2);
    expect(removeButtons[0]).toBeDisabled();
    expect(removeButtons[1]).toBeEnabled();

    const user = userEvent.setup();
    await user.click(removeButtons[0]);
    expect(apiRequestMock).toHaveBeenCalledTimes(1);

    await user.click(removeButtons[1]);
    await waitFor(() => {
      expect(apiRequestMock).toHaveBeenNthCalledWith(
        2,
        '/admin/users/user-mod/demote-admin',
        { method: 'POST' },
      );
    });
    expect(confirmSpy).toHaveBeenCalledTimes(1);
  });
});
