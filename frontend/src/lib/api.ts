import type {
  DashboardOverviewResponse,
  HabitStatusDto,
  HealthResponse,
  PagedExpensesResponse,
} from '../types/api';

const BASE_URL = (import.meta.env.VITE_API_BASE_URL ?? 'http://localhost:5026').replace(/\/+$/, '');

async function request<T>(path: string, init?: RequestInit): Promise<T> {
  const res = await fetch(`${BASE_URL}${path}`, {
    ...init,
    headers: {
      Accept: 'application/json',
      ...(init?.headers ?? {}),
    },
  });

  if (!res.ok) {
    const text = await res.text().catch(() => '');
    throw new Error(`API ${res.status}: ${text || res.statusText}`);
  }

  if (res.status === 204) {
    return undefined as T;
  }

  return (await res.json()) as T;
}

export const api = {
  getHealth: () => request<HealthResponse>('/health'),

  getOverview: (month?: string) => {
    const qs = month ? `?month=${encodeURIComponent(month)}` : '';
    return request<DashboardOverviewResponse>(`/api/dashboard/overview${qs}`);
  },

  getExpenses: (params?: {
    bucket?: string;
    category?: string;
    search?: string;
    from?: string;
    to?: string;
    limit?: number;
    offset?: number;
  }) => {
    const searchParams = new URLSearchParams();
    if (params?.bucket) searchParams.set('bucket', params.bucket);
    if (params?.category) searchParams.set('category', params.category);
    if (params?.search) searchParams.set('search', params.search);
    if (params?.from) searchParams.set('from', params.from);
    if (params?.to) searchParams.set('to', params.to);
    if (params?.limit !== undefined) searchParams.set('limit', String(params.limit));
    if (params?.offset !== undefined) searchParams.set('offset', String(params.offset));
    const qs = searchParams.toString();
    return request<PagedExpensesResponse>(`/api/expenses${qs ? `?${qs}` : ''}`);
  },

  deleteExpense: (id: string) =>
    request<void>(`/api/expenses/${encodeURIComponent(id)}`, { method: 'DELETE' }),

  getHabits: (days = 7) => request<HabitStatusDto[]>(`/api/habits?days=${days}`),
};