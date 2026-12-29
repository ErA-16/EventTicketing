import { beforeEach, describe, expect, it, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { apiRequest } from '../../api/client';
import type { Role, Wallet, WalletTransactionType } from '../../api/types';
import { WalletPage } from './WalletPage';

const authState = vi.hoisted(() => ({ role: 'Attendee' as Role | null }));
const toastMock = vi.hoisted(() => ({
  success: vi.fn(),
  error: vi.fn(),
}));

vi.mock('../../api/client', async (importOriginal) => ({
  ...(await importOriginal<typeof import('../../api/client')>()),
  apiRequest: vi.fn(),
}));

vi.mock('../../context/AuthContext', () => ({
  useAuth: () => ({ role: authState.role }),
}));

vi.mock('../../context/ToastContext', () => ({
  useToast: () => toastMock,
}));

const apiRequestMock = vi.mocked(apiRequest);

function makeWallet(
  items: Array<{ type: WalletTransactionType; amount: number; reference: string }>,
  balance = 0,
): Wallet {
  return {
    balance,
    transactions: items.map((item, index) => ({
      id: `tx-${index}`,
      type: item.type,
      amount: item.amount,
      reference: item.reference,
      createdAt: '2026-12-28T12:00:00Z',
    })),
  };
}

function renderWallet() {
  return render(
    <MemoryRouter>
      <WalletPage />
    </MemoryRouter>,
  );
}

describe('WalletPage', () => {
  beforeEach(() => {
    authState.role = 'Attendee';
    apiRequestMock.mockReset();
    toastMock.success.mockReset();
    toastMock.error.mockReset();
  });

  it('shows funding controls and all four ledger labels for attendees', async () => {
    apiRequestMock.mockResolvedValue(
      makeWallet(
        [
          { type: 'Fund', amount: 5000, reference: 'FUND-ABC' },
          { type: 'Purchase', amount: -300, reference: 'TCK-1' },
          { type: 'TicketSale', amount: 270, reference: 'TCK-1' },
          { type: 'PlatformCommission', amount: 30, reference: 'TCK-1' },
        ],
        4700,
      ),
    );

    renderWallet();

    expect(await screen.findByText('Wallet top-up')).toBeInTheDocument();
    expect(screen.getByText('Ticket purchase')).toBeInTheDocument();
    expect(screen.getByText('Ticket sale')).toBeInTheDocument();
    expect(screen.getByText('Platform commission')).toBeInTheDocument();
    expect(screen.getByText(/Fund · FUND-ABC/)).toBeInTheDocument();
    expect(screen.getByText(/Purchase · TCK-1/)).toBeInTheDocument();
    expect(screen.getByText(/TicketSale · TCK-1/)).toBeInTheDocument();
    expect(screen.getByText(/PlatformCommission · TCK-1/)).toBeInTheDocument();

    const user = userEvent.setup();
    await user.click(screen.getByRole('button', { name: 'Add ₦5,000' }));
    expect(apiRequestMock).toHaveBeenLastCalledWith('/wallet/fund', {
      method: 'POST',
      body: { amount: 5000 },
    });
  });

  it('renders positive amounts with a plus sign and negative amounts with a minus', async () => {
    apiRequestMock.mockResolvedValue(
      makeWallet([
        { type: 'TicketSale', amount: 270.5, reference: 'TCK-1' },
        { type: 'Purchase', amount: -300, reference: 'TCK-2' },
      ]),
    );

    const { container } = renderWallet();
    await screen.findByText('Ticket sale');

    const amounts = Array.from(container.querySelectorAll('.amt')).map(
      (node) => node.textContent ?? '',
    );
    expect(amounts[0].startsWith('+')).toBe(true);
    expect(amounts[0]).toContain('270.50');
    expect(amounts[1].startsWith('-')).toBe(true);
    expect(amounts[1]).toContain('300');
  });

  it('hides funding controls and shows read-only notice for organizers', async () => {
    authState.role = 'Organizer';
    apiRequestMock.mockResolvedValue(
      makeWallet(
        [{ type: 'TicketSale', amount: 90, reference: 'TCK-9' }],
        90,
      ),
    );

    renderWallet();

    expect(await screen.findByText('Ticket sale')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Add ₦/ })).not.toBeInTheDocument();
    expect(screen.getByText(/Organizer wallets are read-only/i)).toBeInTheDocument();
  });

  it('hides funding controls and shows commission notice and empty state for admins', async () => {
    authState.role = 'Admin';
    apiRequestMock.mockResolvedValue(
      makeWallet(
        [{ type: 'PlatformCommission', amount: 10, reference: 'TCK-10' }],
        10,
      ),
    );

    renderWallet();

    expect(await screen.findByText('Platform commission')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Add ₦/ })).not.toBeInTheDocument();
    expect(screen.getByText(/Admin wallets are read-only/i)).toBeInTheDocument();
  });

  it('shows role-specific empty state copy for admins with no activity', async () => {
    authState.role = 'Admin';
    apiRequestMock.mockResolvedValue(makeWallet([]));

    renderWallet();

    expect(
      await screen.findByText(/Commission from ticket sales will appear here/i),
    ).toBeInTheDocument();
  });
});
