import { beforeEach, describe, expect, it, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { apiRequest } from '../../api/client';
import type { EventResponse } from '../../api/types';
import { AdminEventsPage } from './AdminEventsPage';

vi.mock('../../api/client', async (importOriginal) => ({
  ...(await importOriginal<typeof import('../../api/client')>()),
  apiRequest: vi.fn(),
}));

const toastMock = vi.hoisted(() => ({
  success: vi.fn(),
  error: vi.fn(),
}));

vi.mock('../../context/ToastContext', () => ({
  useToast: () => toastMock,
}));

const apiRequestMock = vi.mocked(apiRequest);

function makeEvent(
  id: string,
  title: string,
  status: EventResponse['status'],
  startsAt: string,
): EventResponse {
  return {
    id,
    organizerId: 'org-1',
    organizerName: 'Demo Nights',
    title,
    description: 'Description',
    venue: 'Victoria Island Rooftop, Lagos',
    startsAt,
    imageUrl: null,
    status,
    rejectionReason: null,
    ticketsLeft: 50,
    minPrice: 5000,
    ticketTypes: [],
    createdAt: '2026-10-01T00:00:00Z',
  } as unknown as EventResponse;
}

describe('AdminEventsPage public page links', () => {
  beforeEach(() => {
    apiRequestMock.mockReset();
  });

  it('links future published events to public page and explains hidden state for past published events', async () => {
    const futureIso = new Date(Date.now() + 5 * 86400_000).toISOString();
    const pastIso = new Date(Date.now() - 5 * 86400_000).toISOString();

    apiRequestMock.mockResolvedValueOnce({
      items: [
        makeEvent('ev-future', 'Future Neon', 'Published', futureIso),
        makeEvent('ev-past', 'Neon Frequency', 'Published', pastIso),
      ],
      nextCursor: null,
      hasMore: false,
    });

    render(
      <MemoryRouter>
        <AdminEventsPage />
      </MemoryRouter>,
    );

    const link = await screen.findByRole('link', { name: 'Public page' });
    expect(link).toHaveAttribute('href', '/events/ev-future');
    expect(screen.getAllByRole('link', { name: 'Public page' })).toHaveLength(1);
    expect(screen.getByText('Past · hidden from public')).toBeInTheDocument();
  });
});
