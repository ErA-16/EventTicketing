import { beforeEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { ApiError, apiRequest } from '../../api/client';
import { AdminSettingsPage } from './AdminSettingsPage';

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

function renderPage() {
  return render(
    <MemoryRouter>
      <AdminSettingsPage />
    </MemoryRouter>,
  );
}

describe('AdminSettingsPage', () => {
  beforeEach(() => {
    apiRequestMock.mockReset();
    toastMock.success.mockReset();
    toastMock.error.mockReset();
  });

  it('lets the main admin load and save a commission percentage', async () => {
    apiRequestMock
      .mockResolvedValueOnce({ commissionPercent: 10, isMainAdmin: true })
      .mockResolvedValueOnce({ commissionPercent: 20.5, isMainAdmin: true });

    renderPage();

    const input = (await screen.findByLabelText(
      /Commission percentage/i,
    )) as HTMLInputElement;
    expect(input.value).toBe('10');

    const user = userEvent.setup();
    await user.clear(input);
    await user.type(input, '20.5');
    await user.click(
      screen.getByRole('button', { name: 'Save commission rate' }),
    );

    await waitFor(() => {
      expect(apiRequestMock).toHaveBeenNthCalledWith(
        2,
        '/admin/settings/commission',
        { method: 'PUT', body: { commissionPercent: 20.5 } },
      );
    });
    expect(toastMock.success).toHaveBeenCalledWith(
      'Commission rate updated to 20.5%.',
    );
  });

  it('rejects out-of-range input before calling the API', async () => {
    apiRequestMock.mockResolvedValueOnce({
      commissionPercent: 10,
      isMainAdmin: true,
    });

    renderPage();

    const input = await screen.findByLabelText(/Commission percentage/i);
    const user = userEvent.setup();
    await user.clear(input);
    await user.type(input, '5');
    await user.click(
      screen.getByRole('button', { name: 'Save commission rate' }),
    );

    expect(toastMock.error).toHaveBeenCalledWith(
      'Commission must be between 10% and 50% with at most two decimal places.',
    );
    expect(apiRequestMock).toHaveBeenCalledTimes(1);
  });

  it('surfaces API validation errors when the backend rejects the rate', async () => {
    apiRequestMock
      .mockResolvedValueOnce({ commissionPercent: 10, isMainAdmin: true })
      .mockRejectedValueOnce(
        new ApiError(400, 'validation_failed', 'One or more fields are invalid.', [
          'Commission percent must be between 10 and 50 with at most two decimal places.',
        ]),
      );

    renderPage();

    const input = await screen.findByLabelText(/Commission percentage/i);
    const user = userEvent.setup();
    await user.clear(input);
    await user.type(input, '15');
    await user.click(
      screen.getByRole('button', { name: 'Save commission rate' }),
    );

    await waitFor(() => {
      expect(toastMock.error).toHaveBeenCalledWith(
        'Commission percent must be between 10 and 50 with at most two decimal places.',
      );
    });
  });

  it('shows read-only rate without edit form for non-main admin moderators', async () => {
    apiRequestMock.mockResolvedValueOnce({
      commissionPercent: 15.5,
      isMainAdmin: false,
    });

    renderPage();

    expect(await screen.findByText('15.5%')).toBeInTheDocument();
    expect(
      screen.getByText(/Only the main admin can change the platform commission/i),
    ).toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: /Save commission rate/i }),
    ).not.toBeInTheDocument();
    expect(screen.queryByLabelText(/Commission percentage/i)).not.toBeInTheDocument();
    expect(apiRequestMock).toHaveBeenCalledTimes(1);
  });
});
