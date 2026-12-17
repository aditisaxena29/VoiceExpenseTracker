import type {
  DashboardOverviewResponse,
  ExpenseItemDto,
  HabitStatusDto,
  HealthResponse,
  PagedExpensesResponse,
  UpdateExpenseRequest,
  VoiceUploadResponse,
  CreateHabitRequest, 
  HabitDefinitionDto, 
  HabitLogPoint, 
  LogHabitRequest, 
  UpdateHabitRequest
} from '../types/api';

const BASE_URL = (import.meta.env.VITE_API_BASE_URL ?? 'http://localhost:5026').replace(/\/+$/, '');
const VOICE_UPLOAD_PATH = import.meta.env.VITE_VOICE_UPLOAD_PATH ?? '/api/voice/ingest-audio';
const VOICE_FIELD_NAME = import.meta.env.VITE_VOICE_FIELD_NAME ?? 'audio';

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

  updateExpense: (id: string, payload: UpdateExpenseRequest) =>
    request<ExpenseItemDto>(`/api/expenses/${encodeURIComponent(id)}`, {
      method: 'PUT',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(payload),
    }),

  deleteExpense: (id: string) =>
    request<void>(`/api/expenses/${encodeURIComponent(id)}`, { method: 'DELETE' }),

  uploadVoiceNote: async (audio: Blob | File, filename = 'voice-note.webm') => {
    const form = new FormData();
    form.append(VOICE_FIELD_NAME, audio, audio instanceof File ? audio.name : filename);
    const normalizedPath = VOICE_UPLOAD_PATH.startsWith('/')
      ? VOICE_UPLOAD_PATH
      : `/${VOICE_UPLOAD_PATH}`;

    const res = await fetch(`${BASE_URL}${normalizedPath}`, {
      method: 'POST',
      body: form,
    });

    if (!res.ok) {
      const text = await res.text().catch(() => '');
      throw new Error(`Upload failed (${res.status}): ${text || res.statusText}`);
    }

    return (await res.json()) as VoiceUploadResponse;
  },

  getHabits: (days = 7) => request<HabitStatusDto[]>(`/api/habits?days=${days}`),

  createHabit: (payload: CreateHabitRequest) =>
    request<HabitDefinitionDto>('/api/habits', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(payload),
    }),

  updateHabit: (id: string, payload: UpdateHabitRequest) =>
    request<HabitDefinitionDto>(`/api/habits/${encodeURIComponent(id)}`, {
      method: 'PUT',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(payload),
    }),

  logHabit: (habitId: string, payload: LogHabitRequest) =>
    request<HabitLogPoint>(`/api/habits/${encodeURIComponent(habitId)}/logs`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(payload),
    }),

  deleteHabitLog: (logId: string) =>
    request<void>(`/api/habits/logs/${encodeURIComponent(logId)}`, {
      method: 'DELETE',
    }),
};