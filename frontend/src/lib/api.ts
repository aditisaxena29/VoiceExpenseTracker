import { supabase } from './supabase';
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
  UpdateHabitRequest,
  AnalyticsQueryResult,
  BudgetProfileSummary,
  UpdateBudgetProfileRequest,
  WeeklyReportItem,
  UserProfileResponse,
  UpdateProfileRequest,
  TelegramLinkStatus,
  GeneratedTelegramLinkCode,
} from '../types/api';

const BASE_URL = (import.meta.env.VITE_API_BASE_URL ?? 'http://localhost:5026').replace(/\/+$/, '');
const VOICE_UPLOAD_PATH = import.meta.env.VITE_VOICE_UPLOAD_PATH ?? '/api/voice/ingest-audio';
const VOICE_FIELD_NAME = import.meta.env.VITE_VOICE_FIELD_NAME ?? 'audio';

async function getAccessToken(): Promise<string> {
  const { data, error } = await supabase.auth.getSession();
  const token = data.session?.access_token;
  if (error || !token) {
    throw new Error('Your session is missing or expired. Please sign in again.');
  }
  return token;
}

async function authorizedFetch(path: string, init?: RequestInit): Promise<Response> {
  const sendWithToken = async (token: string) => {
    const headers = new Headers(init?.headers);
    headers.set('Authorization', `Bearer ${token}`);
    if (!headers.has('Accept')) {
      headers.set('Accept', 'application/json');
    }
    return fetch(`${BASE_URL}${path}`, {
      ...init,
      headers,
    });
  };

  let res = await sendWithToken(await getAccessToken());

  if (res.status === 401) {
    const { data: refreshed, error: refreshError } = await supabase.auth.refreshSession();
    const nextToken = refreshed.session?.access_token;

    if (!refreshError && nextToken) {
      res = await sendWithToken(nextToken);
    }

    if (res.status === 401) {
      await supabase.auth.signOut().catch(() => {});
      throw new Error('Session expired. Please sign in again.');
    }
  }

  return res;
}

async function request<T>(path: string, init?: RequestInit): Promise<T> {
  const res = await authorizedFetch(path, init);

  if (!res.ok) {
    const text = await res.text().catch(() => '');
    throw new Error(`API ${res.status}: ${text || res.statusText}`);
  }

  if (res.status === 204) {
    return undefined as T;
  }

  return (await res.json()) as T;
}

function normalizeAnalyticsResponse(raw: Record<string, unknown>): AnalyticsQueryResult {
  const answer = String(
    raw.answer ??
      raw.summary ??
      raw.explanation ??
      raw.naturalLanguageAnswer ??
      raw.message ??
      'Query completed.',
  );

  const sqlValue = raw.sql ?? raw.generatedSql ?? raw.executedSql ?? raw.querySql ?? null;
  const sql = typeof sqlValue === 'string' && sqlValue.trim().length > 0 ? sqlValue.trim() : null;

  const rawRows = Array.isArray(raw.rows)
    ? raw.rows
    : Array.isArray(raw.results)
      ? raw.results
      : Array.isArray(raw.data)
        ? raw.data
        : [];

  const rows: Record<string, unknown>[] = rawRows.map((row) =>
    row && typeof row === 'object' && !Array.isArray(row)
      ? (row as Record<string, unknown>)
      : { value: row },
  );

  const explicitCols = Array.isArray(raw.columns)
    ? raw.columns.map((c) => String(c))
    : [];

  const columns =
    explicitCols.length > 0
      ? explicitCols
      : rows.length > 0
        ? Object.keys(rows[0])
        : [];

  const rowCount = typeof raw.rowCount === 'number' ? raw.rowCount : rows.length;

  const execRaw = raw.executionMs ?? raw.elapsedMs ?? raw.durationMs;
  const executionMs = typeof execRaw === 'number' ? execRaw : undefined;

  const transcriptVal = raw.transcript ?? raw.rawTranscript;
  const transcript = typeof transcriptVal === 'string' ? transcriptVal : undefined;

  const questionVal = raw.question;
  const question = typeof questionVal === 'string' ? questionVal : undefined;

  return {
    question,
    transcript,
    answer,
    sql,
    columns,
    rows,
    rowCount,
    executionMs,
    raw,
  };
}

function normalizeWeeklyReport(raw: Record<string, unknown>, index: number): WeeklyReportItem {
  const pickString = (...keys: string[]): string | null => {
    for (const k of keys) {
      const val = raw[k];
      if (typeof val === 'string' && val.trim().length > 0) return val.trim();
    }
    return null;
  };

  const pickNumber = (...keys: string[]): number | null => {
    for (const k of keys) {
      const val = raw[k];
      if (typeof val === 'number' && Number.isFinite(val)) return val;
      if (typeof val === 'string' && val.trim() !== '' && Number.isFinite(Number(val))) {
        return Number(val);
      }
    }
    return null;
  };

  const id = pickString('id', 'report_id') ?? `report-${index}`;
  const weekStart = pickString('week_start', 'weekStart', 'period_start', 'periodStart');
  const weekEnd = pickString('week_end', 'weekEnd', 'period_end', 'periodEnd');
  const createdAt = pickString('created_at', 'createdAt', 'sent_at', 'sentAt', 'generated_at');

  const summary =
    pickString(
      'ai_summary',
      'aiSummary',
      'summary_markdown',
      'summaryMarkdown',
      'coaching_summary',
      'coachingSummary',
      'narrative',
      'summary',
      'body_markdown',
      'bodyMarkdown',
      'report_markdown',
      'content',
      'body',
    ) ?? 'No text summary recorded for this digest.';

  const totalSpent = pickNumber('total_spent', 'totalSpent', 'week_total_spent');
  const deliveryChannel = pickString('deliveredVia', 'delivery_channel', 'deliveryChannel', 'channel');
  const status = pickString('delivery_status', 'deliveryStatus', 'status');

  return {
    id,
    weekStart,
    weekEnd,
    createdAt,
    summary,
    totalSpent,
    deliveryChannel,
    status,
    raw,
  };
}

export const api = {
  getHealth: async (): Promise<HealthResponse> => {
    const res = await fetch(`${BASE_URL}/health`, {
      headers: { Accept: 'application/json' },
    });
    if (!res.ok) {
      const text = await res.text().catch(() => '');
      throw new Error(`API ${res.status}: ${text || res.statusText}`);
    }
    return (await res.json()) as HealthResponse;
  },

  getProfile: () => request<UserProfileResponse>('/api/profile'),

  updateProfile: (payload: UpdateProfileRequest) =>
    request<UserProfileResponse>('/api/profile', {
      method: 'PUT',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(payload),
    }),

  clearAccountData: () =>
    request<void>('/api/profile', { method: 'DELETE' }),

  getTelegramStatus: () => request<TelegramLinkStatus>('/api/telegram/status'),

  createTelegramLinkCode: () =>
    request<GeneratedTelegramLinkCode>('/api/telegram/link-code', {
      method: 'POST',
    }),

  unlinkTelegram: () =>
    request<{ linked: boolean; wasLinked: boolean }>('/api/telegram/unlink', {
      method: 'POST',
    }),

  getBudgetProfile: () => request<BudgetProfileSummary>('/api/budget/profile'),

  updateBudgetProfile: (payload: UpdateBudgetProfileRequest) =>
    request<BudgetProfileSummary>('/api/budget/profile', {
      method: 'PUT',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(payload),
    }),

  getWeeklyReports: async (limit = 20) => {
    const rawList = await request<Record<string, unknown>[]>(`/api/reports/weekly?limit=${limit}`);
    return rawList.map(normalizeWeeklyReport);
  },

  runWeeklyReportNow: () =>
    request<Record<string, unknown>>('/api/reports/weekly/run', { method: 'POST' }),

  enqueueWeeklyReport: () =>
    request<Record<string, unknown>>('/api/reports/weekly/enqueue', { method: 'POST' }),

  queryAnalytics: async (question: string) => {
    const raw = await request<Record<string, unknown>>('/api/analytics/query', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ question }),
    });
    return normalizeAnalyticsResponse(raw);
  },

  queryAnalyticsAudio: async (audio: Blob | File, filename = 'analytics-query.webm') => {
    const form = new FormData();
    form.append('audio', audio, audio instanceof File ? audio.name : filename);

    const res = await authorizedFetch('/api/analytics/query-audio', {
      method: 'POST',
      body: form,
    });

    if (!res.ok) {
      const text = await res.text().catch(() => '');
      throw new Error(`API ${res.status}: ${text || res.statusText}`);
    }

    const raw = (await res.json()) as Record<string, unknown>;
    return normalizeAnalyticsResponse(raw);
  },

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

    const res = await authorizedFetch(normalizedPath, {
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