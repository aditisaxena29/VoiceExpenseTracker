import { useCallback, useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import {
  AlertTriangle,
  ArrowRight,
  Flame,
  PiggyBank,
  RefreshCw,
  TrendingUp,
  Wallet,
} from 'lucide-react';
import {
  Bar,
  BarChart,
  CartesianGrid,
  Cell,
  Pie,
  PieChart,
  ResponsiveContainer,
  Tooltip,
  XAxis,
  YAxis,
} from 'recharts';
import { api } from '../lib/api';
import { currentMonthIso, formatDateTime, formatINR, formatShortDate } from '../lib/format';
import type { BucketSnapshot, DashboardOverviewResponse } from '../types/api';

const BUCKET_META: Record<
  string,
  { label: string; bar: string; badge: string; accent: string }
> = {
  needs: {
    label: 'Needs',
    bar: 'bg-emerald-500',
    badge: 'bg-emerald-500/15 text-emerald-300 border-emerald-500/30',
    accent: 'text-emerald-400',
  },
  wants: {
    label: 'Wants',
    bar: 'bg-amber-500',
    badge: 'bg-amber-500/15 text-amber-300 border-amber-500/30',
    accent: 'text-amber-400',
  },
  invest: {
    label: 'Investments',
    bar: 'bg-sky-500',
    badge: 'bg-sky-500/15 text-sky-300 border-sky-500/30',
    accent: 'text-sky-400',
  },
};

const CATEGORY_COLORS = ['#38bdf8', '#10b981', '#f59e0b', '#a78bfa', '#fb7185', '#2dd4bf'];

export function OverviewPage() {
  const [month, setMonth] = useState<string>(currentMonthIso());
  const [data, setData] = useState<DashboardOverviewResponse | null>(null);
  const [loading, setLoading] = useState<boolean>(true);
  const [error, setError] = useState<string | null>(null);

  const loadOverview = useCallback(async (selectedMonth: string) => {
    setLoading(true);
    setError(null);
    try {
      const res = await api.getOverview(selectedMonth);
      setData(res);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Failed to load dashboard overview.');
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => {
    void loadOverview(month);
  }, [month, loadOverview]);

  const avgHabitPct =
    data && data.habits.length > 0
      ? Math.round(data.habits.reduce((sum, h) => sum + h.completionPct, 0) / data.habits.length)
      : 0;

  const remainingTotal = data
    ? Math.max(0, data.budgetProfile.monthlyIncome - data.totalSpent)
    : 0;

  return (
    <div className="space-y-6">
      {/* Header */}
      <div className="flex flex-col sm:flex-row sm:items-center sm:justify-between gap-4">
        <div>
          <h2 className="text-2xl font-bold tracking-tight text-white">Financial &amp; Habit Overview</h2>
          <p className="text-sm text-slate-400 mt-0.5">
            Live snapshot from your Telegram voice logs and PostgreSQL rules engine.
          </p>
        </div>

        <div className="flex items-center gap-2.5">
          <input
            type="month"
            value={month}
            onChange={(e) => setMonth(e.target.value)}
            className="rounded-lg bg-slate-900 border border-slate-700 px-3 py-2 text-sm text-slate-100 focus:outline-none focus:border-emerald-500"
          />
          <button
            type="button"
            onClick={() => void loadOverview(month)}
            disabled={loading}
            className="inline-flex items-center gap-2 rounded-lg bg-slate-800 hover:bg-slate-700 disabled:opacity-50 border border-slate-700 px-3.5 py-2 text-sm font-medium text-slate-100 transition-colors cursor-pointer"
          >
            <RefreshCw className={`h-4 w-4 ${loading ? 'animate-spin' : ''}`} />
            Refresh
          </button>
        </div>
      </div>

      {/* Error State */}
      {error && (
        <div className="rounded-xl border border-rose-500/40 bg-rose-950/40 p-4 flex items-start gap-3 text-rose-200">
          <AlertTriangle className="h-5 w-5 text-rose-400 shrink-0 mt-0.5" />
          <div className="text-sm">
            <p className="font-semibold">Could not reach the backend API</p>
            <p className="text-rose-300/90 mt-0.5">{error}</p>
            <p className="text-xs text-rose-300/70 mt-1">
              Verify <code>dotnet run</code> is running on <code>http://localhost:5026</code>.
            </p>
          </div>
        </div>
      )}

      {/* Loading Skeleton */}
      {loading && !data && (
        <div className="grid grid-cols-1 sm:grid-cols-2 lg:grid-cols-4 gap-4">
          {[1, 2, 3, 4].map((i) => (
            <div
              key={i}
              className="h-28 rounded-xl bg-slate-900/80 border border-slate-800 animate-pulse"
            />
          ))}
        </div>
      )}

      {data && (
        <>
          {/* Top KPI Strip */}
          <div className="grid grid-cols-1 sm:grid-cols-2 lg:grid-cols-4 gap-4">
            <KpiCard
              title="Total Logged Spend"
              value={formatINR(data.totalSpent)}
              sub={`${data.transactionCount} transaction${data.transactionCount === 1 ? '' : 's'} in ${data.month}`}
              icon={<Wallet className="h-4 w-4 text-emerald-400" />}
            />
            <KpiCard
              title="Monthly Income"
              value={formatINR(data.budgetProfile.monthlyIncome)}
              sub={`${formatINR(remainingTotal)} unallocated remaining`}
              icon={<PiggyBank className="h-4 w-4 text-sky-400" />}
            />
            <KpiCard
              title="Budget Split Rule"
              value={`${data.budgetProfile.needsPct} / ${data.budgetProfile.wantsPct} / ${data.budgetProfile.investPct}`}
              sub="Needs / Wants / Investments"
              icon={<TrendingUp className="h-4 w-4 text-amber-400" />}
            />
            <KpiCard
              title="7-Day Habit Pace"
              value={`${avgHabitPct}%`}
              sub={`${data.habits.length} active habit${data.habits.length === 1 ? '' : 's'} tracked`}
              icon={<Flame className="h-4 w-4 text-orange-400" />}
            />
          </div>

          {/* Bucket Gauges */}
          <div className="grid grid-cols-1 md:grid-cols-3 gap-4">
            {data.buckets.map((b) => (
              <BucketCard key={b.bucket} bucket={b} />
            ))}
          </div>

          {/* Charts Row */}
          <div className="grid grid-cols-1 lg:grid-cols-3 gap-6">
            {/* Daily Spend Trend */}
            <div className="lg:col-span-2 rounded-xl bg-slate-900/70 border border-slate-800 p-5">
              <div className="flex items-center justify-between mb-4">
                <div>
                  <h3 className="text-base font-semibold text-white">Daily Cash Flow</h3>
                  <p className="text-xs text-slate-400">Stacked by Needs, Wants, and Investments</p>
                </div>
                <div className="flex items-center gap-3 text-xs text-slate-400">
                  <span className="flex items-center gap-1.5">
                    <span className="h-2.5 w-2.5 rounded-sm bg-emerald-500" /> Needs
                  </span>
                  <span className="flex items-center gap-1.5">
                    <span className="h-2.5 w-2.5 rounded-sm bg-amber-500" /> Wants
                  </span>
                  <span className="flex items-center gap-1.5">
                    <span className="h-2.5 w-2.5 rounded-sm bg-sky-500" /> Invest
                  </span>
                </div>
              </div>

              {data.dailyTrend.length === 0 ? (
                <EmptyState message="No expenses logged for this month yet." />
              ) : (
                <div className="h-72">
                  <ResponsiveContainer width="100%" height="100%">
                    <BarChart
                      data={data.dailyTrend.map((d) => ({
                        ...d,
                        label: formatShortDate(d.date),
                      }))}
                      margin={{ top: 8, right: 8, left: 0, bottom: 0 }}
                    >
                      <CartesianGrid strokeDasharray="3 3" stroke="#1e293b" />
                      <XAxis dataKey="label" stroke="#94a3b8" fontSize={12} />
                      <YAxis
                        stroke="#94a3b8"
                        fontSize={12}
                        tickFormatter={(v) => `₹${Number(v).toLocaleString('en-IN')}`}
                      />
                      <Tooltip
                        contentStyle={{
                          backgroundColor: '#0f172a',
                          borderColor: '#334155',
                          borderRadius: '0.75rem',
                          color: '#f8fafc',
                        }}
                        formatter={(value) => formatINR(Number(value ?? 0))}
                      />
                      <Bar dataKey="needs" name="Needs" stackId="a" fill="#10b981" radius={[0, 0, 0, 0]} />
                      <Bar dataKey="wants" name="Wants" stackId="a" fill="#f59e0b" radius={[0, 0, 0, 0]} />
                      <Bar dataKey="invest" name="Invest" stackId="a" fill="#38bdf8" radius={[4, 4, 0, 0]} />
                    </BarChart>
                  </ResponsiveContainer>
                </div>
              )}
            </div>

            {/* Category Breakdown */}
            <div className="rounded-xl bg-slate-900/70 border border-slate-800 p-5 flex flex-col">
              <div className="mb-3">
                <h3 className="text-base font-semibold text-white">By Category</h3>
                <p className="text-xs text-slate-400">Share of monthly spend</p>
              </div>

              {data.categories.length === 0 ? (
                <EmptyState message="No category data yet." />
              ) : (
                <>
                  <div className="h-48">
                    <ResponsiveContainer width="100%" height="100%">
                      <PieChart>
                        <Pie
                          data={data.categories}
                          dataKey="total"
                          nameKey="category"
                          cx="50%"
                          cy="50%"
                          innerRadius={48}
                          outerRadius={76}
                          paddingAngle={3}
                        >
                          {data.categories.map((entry, idx) => (
                            <Cell
                              key={entry.category}
                              fill={CATEGORY_COLORS[idx % CATEGORY_COLORS.length]}
                            />
                          ))}
                        </Pie>
                        <Tooltip
                          contentStyle={{
                            backgroundColor: '#0f172a',
                            borderColor: '#334155',
                            borderRadius: '0.75rem',
                            color: '#f8fafc',
                          }}
                          formatter={(value) => formatINR(Number(value ?? 0))}
                        />
                      </PieChart>
                    </ResponsiveContainer>
                  </div>

                  <ul className="mt-3 space-y-2 text-xs">
                    {data.categories.slice(0, 6).map((c, idx) => (
                      <li key={`${c.category}-${c.bucket}`} className="flex items-center justify-between gap-2">
                        <span className="flex items-center gap-2 min-w-0">
                          <span
                            className="h-2.5 w-2.5 rounded-full shrink-0"
                            style={{ backgroundColor: CATEGORY_COLORS[idx % CATEGORY_COLORS.length] }}
                          />
                          <span className="truncate text-slate-200">{c.category}</span>
                          <span className="text-slate-500">({c.txCount})</span>
                        </span>
                        <span className="font-semibold text-slate-100 shrink-0">
                          {formatINR(c.total)}
                        </span>
                      </li>
                    ))}
                  </ul>
                </>
              )}
            </div>
          </div>

          {/* Bottom Row: Recent Expenses & Active Habits */}
          <div className="grid grid-cols-1 lg:grid-cols-3 gap-6">
            {/* Recent Transactions */}
            <div className="lg:col-span-2 rounded-xl bg-slate-900/70 border border-slate-800 p-5">
              <div className="flex items-center justify-between mb-4">
                <h3 className="text-base font-semibold text-white">Recent Transactions</h3>
                <Link
                  to="/expenses"
                  className="inline-flex items-center gap-1 text-xs font-medium text-emerald-400 hover:text-emerald-300"
                >
                  View all <ArrowRight className="h-3.5 w-3.5" />
                </Link>
              </div>

              {data.recentExpenses.length === 0 ? (
                <EmptyState message="Send a voice note to your Telegram bot to log your first expense." />
              ) : (
                <div className="divide-y divide-slate-800/80">
                  {data.recentExpenses.map((tx) => {
                    const meta = BUCKET_META[tx.bucket.toLowerCase()] ?? BUCKET_META.wants;
                    return (
                      <div
                        key={tx.id}
                        className="py-3 flex items-center justify-between gap-3 text-sm"
                      >
                        <div className="min-w-0">
                          <div className="flex items-center gap-2">
                            <span className="font-medium text-slate-100 truncate">
                              {tx.merchant || tx.description || tx.category}
                            </span>
                            <span
                              className={`text-[11px] px-2 py-0.5 rounded-full border capitalize ${meta.badge}`}
                            >
                              {tx.bucket}
                            </span>
                          </div>
                          <p className="text-xs text-slate-400 mt-0.5 truncate">
                            {tx.category}
                            {tx.description && tx.merchant ? ` · ${tx.description}` : ''} ·{' '}
                            {formatDateTime(tx.occurredAt)}
                          </p>
                        </div>
                        <span className="font-semibold text-white shrink-0">
                          {formatINR(tx.amount)}
                        </span>
                      </div>
                    );
                  })}
                </div>
              )}
            </div>

            {/* Active Habits */}
            <div className="rounded-xl bg-slate-900/70 border border-slate-800 p-5">
              <div className="flex items-center justify-between mb-4">
                <h3 className="text-base font-semibold text-white">Active Habits (7d)</h3>
                <Link
                  to="/habits"
                  className="inline-flex items-center gap-1 text-xs font-medium text-emerald-400 hover:text-emerald-300"
                >
                  Details <ArrowRight className="h-3.5 w-3.5" />
                </Link>
              </div>

              {data.habits.length === 0 ? (
                <EmptyState message="No active habits logged yet." />
              ) : (
                <div className="space-y-4">
                  {data.habits.map((h) => (
                    <div
                      key={h.id}
                      className="rounded-lg bg-slate-950/60 border border-slate-800 p-3.5"
                    >
                      <div className="flex items-center justify-between gap-2">
                        <span className="font-medium text-sm text-white">{h.name}</span>
                        <span className="inline-flex items-center gap-1 text-xs font-medium text-orange-300 bg-orange-500/15 border border-orange-500/30 px-2 py-0.5 rounded-full">
                          <Flame className="h-3 w-3" />
                          {h.currentStreakDays}d streak
                        </span>
                      </div>
                      <div className="flex items-center justify-between text-xs text-slate-400 mt-2">
                        <span>
                          {h.windowTotal} {h.unit} ({h.daysLogged}/7 days)
                        </span>
                        <span className="font-semibold text-emerald-400">{h.completionPct}%</span>
                      </div>
                      <div className="h-1.5 w-full rounded-full bg-slate-800 mt-2 overflow-hidden">
                        <div
                          className="h-full rounded-full bg-emerald-500 transition-all"
                          style={{ width: `${Math.min(100, h.completionPct)}%` }}
                        />
                      </div>
                    </div>
                  ))}
                </div>
              )}
            </div>
          </div>
        </>
      )}
    </div>
  );
}

function KpiCard({
  title,
  value,
  sub,
  icon,
}: {
  title: string;
  value: string;
  sub: string;
  icon: React.ReactNode;
}) {
  return (
    <div className="rounded-xl bg-slate-900/70 border border-slate-800 p-5">
      <div className="flex items-center justify-between">
        <span className="text-xs font-medium uppercase tracking-wider text-slate-400">{title}</span>
        {icon}
      </div>
      <p className="text-2xl font-bold text-white mt-2">{value}</p>
      <p className="text-xs text-slate-400 mt-1">{sub}</p>
    </div>
  );
}

function BucketCard({ bucket }: { bucket: BucketSnapshot }) {
  const meta = BUCKET_META[bucket.bucket.toLowerCase()] ?? BUCKET_META.needs;
  const pct = Math.min(100, Math.max(0, bucket.utilizationPct));

  return (
    <div
      className={`rounded-xl border p-5 ${
        bucket.isOverBudget
          ? 'bg-rose-950/30 border-rose-500/40'
          : 'bg-slate-900/70 border-slate-800'
      }`}
    >
      <div className="flex items-center justify-between">
        <span className="text-sm font-semibold text-white">{meta.label}</span>
        <span
          className={`text-xs font-semibold px-2 py-0.5 rounded-full border ${
            bucket.isOverBudget
              ? 'bg-rose-500/20 text-rose-300 border-rose-500/40'
              : meta.badge
          }`}
        >
          {bucket.utilizationPct}% used
        </span>
      </div>

      <div className="mt-3 flex items-baseline justify-between">
        <span className="text-2xl font-bold text-white">{formatINR(bucket.spentThisMonth)}</span>
        <span className="text-xs text-slate-400">of {formatINR(bucket.monthlyBudget)}</span>
      </div>

      <div className="h-2 w-full rounded-full bg-slate-800 mt-3 overflow-hidden">
        <div
          className={`h-full rounded-full transition-all ${
            bucket.isOverBudget ? 'bg-rose-500' : meta.bar
          }`}
          style={{ width: `${pct}%` }}
        />
      </div>

      <p className="text-xs text-slate-400 mt-2.5">
        {bucket.isOverBudget ? (
          <span className="text-rose-300 font-medium">
            Over budget by {formatINR(Math.abs(bucket.remaining))}
          </span>
        ) : (
          <>
            <span className={`font-medium ${meta.accent}`}>{formatINR(bucket.remaining)}</span>{' '}
            remaining this month
          </>
        )}
      </p>
    </div>
  );
}

function EmptyState({ message }: { message: string }) {
  return (
    <div className="h-40 flex items-center justify-center text-center text-sm text-slate-500 border border-dashed border-slate-800 rounded-lg px-4">
      {message}
    </div>
  );
}