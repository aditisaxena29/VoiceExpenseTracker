export interface HealthResponse {
  status: 'healthy' | 'unhealthy';
  database?: string;
  utc?: string;
  error?: string;
}

export interface BudgetProfileSummary {
  monthlyIncome: number;
  needsPct: number;
  wantsPct: number;
  investPct: number;
}

export interface BucketSnapshot {
  bucket: 'needs' | 'wants' | 'invest' | string;
  monthlyBudget: number;
  spentThisMonth: number;
  remaining: number;
  utilizationPct: number;
  isOverBudget: boolean;
}

export interface CategorySpendRow {
  category: string;
  bucket: string;
  total: number;
  txCount: number;
}

export interface DailySpendPoint {
  date: string;
  total: number;
  needs: number;
  wants: number;
  invest: number;
}

export interface ExpenseItemDto {
  id: string;
  amount: number;
  category: string;
  bucket: string;
  merchant: string | null;
  description: string | null;
  occurredAt: string;
  createdAt: string;
}

export interface HabitLogPoint {
  id: string;
  habitId: string;
  value: number;
  loggedDate: string;
}

export interface HabitStatusDto {
  id: string;
  name: string;
  unit: string;
  targetValue: number;
  cadence: string;
  windowTotal: number;
  daysLogged: number;
  currentStreakDays: number;
  completionPct: number;
  recentLogs: HabitLogPoint[];
}

export interface DashboardOverviewResponse {
  month: string;
  currency: string;
  timezone: string;
  totalSpent: number;
  transactionCount: number;
  budgetProfile: BudgetProfileSummary;
  buckets: BucketSnapshot[];
  categories: CategorySpendRow[];
  dailyTrend: DailySpendPoint[];
  recentExpenses: ExpenseItemDto[];
  habits: HabitStatusDto[];
}

export interface PagedExpensesResponse {
  totalCount: number;
  limit: number;
  offset: number;
  filteredTotal: number;
  items: ExpenseItemDto[];
}

export interface UpdateExpenseRequest {
  amount: number;
  category: string;
  bucket: 'needs' | 'wants' | 'invest';
  merchant: string | null;
  description: string | null;
  occurredAt: string;
}

export interface VoiceUploadResponse {
  transcript?: string;
  rawTranscript?: string;
  text?: string;
  reply?: string;
  message?: string;
  expensesLogged?: number;
  habitsLogged?: number;
  [key: string]: unknown;
}

export interface CreateHabitRequest {
  name: string;
  unit: string;
  targetValue: number;
  cadence: 'daily' | 'weekly';
}

export interface UpdateHabitRequest {
  name: string;
  unit: string;
  targetValue: number;
  cadence: 'daily' | 'weekly';
  isActive: boolean;
}

export interface LogHabitRequest {
  value: number;
  loggedDate?: string;
}

export interface HabitDefinitionDto {
  id: string;
  name: string;
  unit: string;
  targetValue: number;
  cadence: string;
  isActive: boolean;
}

export interface AnalyticsQueryResult {
  question?: string;
  transcript?: string;
  answer: string;
  sql: string | null;
  columns: string[];
  rows: Record<string, unknown>[];
  rowCount: number;
  executionMs?: number;
  raw?: Record<string, unknown>;
}

export interface UpdateBudgetProfileRequest {
  monthlyIncome: number;
  needsPct: number;
  wantsPct: number;
  investPct: number;
}

export interface WeeklyReportItem {
  id: string;
  weekStart: string | null;
  weekEnd: string | null;
  createdAt: string | null;
  summary: string;
  totalSpent: number | null;
  deliveryChannel: string | null;
  status: string | null;
  raw: Record<string, unknown>;
}

export interface UserProfileResponse {
  id: string;
  email: string;
  displayName: string;
  currency: string;
  timezone: string;
  weeklyDigestEnabled: boolean;
  telegramLinked: boolean;
  telegramUsername: string | null;
  createdAt: string;
}

export interface UpdateProfileRequest {
  displayName: string;
  timezone: string;
  weeklyDigestEnabled: boolean;
}

export interface TelegramLinkStatus {
  linked: boolean;
  username: string | null;
}

export interface GeneratedTelegramLinkCode {
  code: string;
  deepLink: string;
  botUsername: string;
  expiresAt: string;
}