import { useCallback, useEffect, useState } from 'react';
import {
  AlertTriangle,
  Calendar,
  CheckCircle2,
  ChevronDown,
  ChevronUp,
  Flame,
  Pencil,
  Plus,
  RefreshCw,
  Target,
  Trash2,
} from 'lucide-react';
import { HabitFormModal } from '../components/HabitFormModal';
import { api } from '../lib/api';
import { formatShortDate } from '../lib/format';
import type { HabitStatusDto } from '../types/api';

const WINDOW_OPTIONS = [7, 14, 30] as const;

function toLocalDateIso(d: Date): string {
  const y = d.getFullYear();
  const m = String(d.getMonth() + 1).padStart(2, '0');
  const day = String(d.getDate()).padStart(2, '0');
  return `${y}-${m}-${day}`;
}

function getLastNDays(count: number): { iso: string; dayLabel: string; shortDate: string }[] {
  const result: { iso: string; dayLabel: string; shortDate: string }[] = [];
  const today = new Date();
  for (let i = count - 1; i >= 0; i--) {
    const d = new Date(today.getFullYear(), today.getMonth(), today.getDate() - i);
    result.push({
      iso: toLocalDateIso(d),
      dayLabel: d.toLocaleDateString('en-IN', { weekday: 'short' }).slice(0, 2),
      shortDate: d.toLocaleDateString('en-IN', { day: '2-digit', month: 'short' }),
    });
  }
  return result;
}

export function HabitsPage() {
  const [days, setDays] = useState<number>(7);
  const [habits, setHabits] = useState<HabitStatusDto[]>([]);
  const [loading, setLoading] = useState<boolean>(true);
  const [error, setError] = useState<string | null>(null);

  const [showCreateModal, setShowCreateModal] = useState(false);
  const [editingHabit, setEditingHabit] = useState<HabitStatusDto | null>(null);

  const loadHabits = useCallback(async (selectedDays: number) => {
    setLoading(true);
    setError(null);
    try {
      const res = await api.getHabits(selectedDays);
      setHabits(res);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Failed to load habits.');
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => {
    void loadHabits(days);
  }, [days, loadHabits]);

  const avgCompletion =
    habits.length > 0
      ? Math.round(habits.reduce((sum, h) => sum + h.completionPct, 0) / habits.length)
      : 0;
  const bestStreak = habits.reduce((max, h) => Math.max(max, h.currentStreakDays), 0);
  const totalCheckIns = habits.reduce((sum, h) => sum + h.recentLogs.length, 0);

  return (
    <div className="space-y-6">
      {/* Header */}
      <div className="flex flex-col sm:flex-row sm:items-center sm:justify-between gap-4">
        <div>
          <h2 className="text-2xl font-bold tracking-tight text-white">Habits &amp; Streaks</h2>
          <p className="text-sm text-slate-400 mt-0.5">
            Track daily and weekly routines logged via Telegram voice notes or quick check-ins.
          </p>
        </div>

        <div className="flex flex-wrap items-center gap-2">
          <div className="inline-flex rounded-lg bg-slate-900 border border-slate-800 p-1">
            {WINDOW_OPTIONS.map((w) => (
              <button
                key={w}
                type="button"
                onClick={() => setDays(w)}
                className={`px-3 py-1 rounded-md text-xs font-medium transition-colors cursor-pointer ${
                  days === w
                    ? 'bg-emerald-500/20 text-emerald-300'
                    : 'text-slate-400 hover:text-slate-100'
                }`}
              >
                {w}d
              </button>
            ))}
          </div>

          <button
            type="button"
            onClick={() => setShowCreateModal(true)}
            className="inline-flex items-center gap-1.5 rounded-lg bg-emerald-500 hover:bg-emerald-400 px-3.5 py-2 text-sm font-semibold text-slate-950 transition-colors cursor-pointer"
          >
            <Plus className="h-4 w-4" />
            New Habit
          </button>

          <button
            type="button"
            onClick={() => void loadHabits(days)}
            disabled={loading}
            className="inline-flex items-center gap-1.5 rounded-lg bg-slate-800 hover:bg-slate-700 disabled:opacity-50 border border-slate-700 px-3 py-2 text-sm font-medium text-slate-100 cursor-pointer"
          >
            <RefreshCw className={`h-4 w-4 ${loading ? 'animate-spin' : ''}`} />
          </button>
        </div>
      </div>

      {/* Error Banner */}
      {error && (
        <div className="rounded-xl border border-rose-500/40 bg-rose-950/40 p-4 flex items-start gap-3 text-rose-200 text-sm">
          <AlertTriangle className="h-5 w-5 text-rose-400 shrink-0 mt-0.5" />
          <span>{error}</span>
        </div>
      )}

      {/* KPI Summary Strip */}
      <div className="grid grid-cols-2 lg:grid-cols-4 gap-4">
        <SummaryTile
          label="Active Habits"
          value={String(habits.length)}
          sub="Tracked routines"
          icon={<Target className="h-4 w-4 text-emerald-400" />}
        />
        <SummaryTile
          label={`${days}-Day Completion`}
          value={`${avgCompletion}%`}
          sub="Average across habits"
          icon={<CheckCircle2 className="h-4 w-4 text-sky-400" />}
        />
        <SummaryTile
          label="Top Active Streak"
          value={`${bestStreak}d`}
          sub="Consecutive days"
          icon={<Flame className="h-4 w-4 text-orange-400" />}
        />
        <SummaryTile
          label={`Check-ins (${days}d)`}
          value={String(totalCheckIns)}
          sub="Logged entries"
          icon={<Calendar className="h-4 w-4 text-violet-400" />}
        />
      </div>

      {/* Habit Cards */}
      {loading && habits.length === 0 ? (
        <div className="grid grid-cols-1 lg:grid-cols-2 gap-5">
          {[1, 2, 3].map((i) => (
            <div
              key={i}
              className="h-64 rounded-xl bg-slate-900/70 border border-slate-800 animate-pulse"
            />
          ))}
        </div>
      ) : habits.length === 0 ? (
        <div className="rounded-xl bg-slate-900/70 border border-dashed border-slate-800 p-10 text-center">
          <p className="text-sm text-slate-300 font-medium">No active habits yet</p>
          <p className="text-xs text-slate-500 mt-1">
            Click “New Habit” above or send a voice note like “Ran 5 km today” on Telegram.
          </p>
        </div>
      ) : (
        <div className="grid grid-cols-1 lg:grid-cols-2 gap-5">
          {habits.map((habit) => (
            <HabitCard
              key={habit.id}
              habit={habit}
              days={days}
              onEdit={() => setEditingHabit(habit)}
              onChanged={() => void loadHabits(days)}
            />
          ))}
        </div>
      )}

      {/* Create / Edit Modal */}
      {(showCreateModal || editingHabit) && (
        <HabitFormModal
          habit={editingHabit}
          onClose={() => {
            setShowCreateModal(false);
            setEditingHabit(null);
          }}
          onSaved={() => {
            setShowCreateModal(false);
            setEditingHabit(null);
            void loadHabits(days);
          }}
        />
      )}
    </div>
  );
}

function HabitCard({
  habit,
  days,
  onEdit,
  onChanged,
}: {
  habit: HabitStatusDto;
  days: number;
  onEdit: () => void;
  onChanged: () => void;
}) {
  const [logValue, setLogValue] = useState<string>(String(habit.targetValue > 0 ? habit.targetValue : 1));
  const [logDate, setLogDate] = useState<string>(toLocalDateIso(new Date()));
  const [submitting, setSubmitting] = useState(false);
  const [deletingLogId, setDeletingLogId] = useState<string | null>(null);
  const [showLogs, setShowLogs] = useState(false);
  const [cardError, setCardError] = useState<string | null>(null);

  const last7Days = getLastNDays(7);
  const totalsByDay = new Map<string, number>();
  for (const log of habit.recentLogs) {
    const key = log.loggedDate.slice(0, 10);
    totalsByDay.set(key, (totalsByDay.get(key) ?? 0) + log.value);
  }

  const windowTarget =
    habit.cadence.toLowerCase() === 'weekly'
      ? Math.round(habit.targetValue * (days / 7) * 10) / 10
      : Math.round(habit.targetValue * days * 10) / 10;

  async function handleQuickLog(e: React.FormEvent) {
    e.preventDefault();
    const numeric = Number(logValue);
    if (!Number.isFinite(numeric) || numeric <= 0) {
      setCardError('Enter a value greater than 0.');
      return;
    }

    setSubmitting(true);
    setCardError(null);
    try {
      await api.logHabit(habit.id, { value: numeric, loggedDate: logDate });
      onChanged();
    } catch (err) {
      setCardError(err instanceof Error ? err.message : 'Could not log habit.');
    } finally {
      setSubmitting(false);
    }
  }

  async function handleDeleteLog(logId: string) {
    setDeletingLogId(logId);
    setCardError(null);
    try {
      await api.deleteHabitLog(logId);
      onChanged();
    } catch (err) {
      setCardError(err instanceof Error ? err.message : 'Could not delete log.');
    } finally {
      setDeletingLogId(null);
    }
  }

  const pctClamped = Math.min(100, Math.max(0, habit.completionPct));

  return (
    <div className="rounded-xl bg-slate-900/70 border border-slate-800 p-5 flex flex-col justify-between space-y-4">
      {/* Top Row */}
      <div className="flex items-start justify-between gap-3">
        <div>
          <div className="flex items-center gap-2">
            <h3 className="text-lg font-semibold text-white">{habit.name}</h3>
            <button
              type="button"
              onClick={onEdit}
              title="Edit target or archive"
              className="p-1 rounded-md text-slate-400 hover:text-emerald-300 hover:bg-slate-800 cursor-pointer"
            >
              <Pencil className="h-3.5 w-3.5" />
            </button>
          </div>
          <p className="text-xs text-slate-400 mt-0.5 capitalize">
            Target: {habit.targetValue} {habit.unit} · {habit.cadence}
          </p>
        </div>

        <span
          className={`inline-flex items-center gap-1 text-xs font-semibold px-2.5 py-1 rounded-full border ${
            habit.currentStreakDays > 0
              ? 'bg-orange-500/15 text-orange-300 border-orange-500/30'
              : 'bg-slate-800 text-slate-400 border-slate-700'
          }`}
        >
          <Flame className="h-3.5 w-3.5" />
          {habit.currentStreakDays}d streak
        </span>
      </div>

      {/* Progress Bar */}
      <div>
        <div className="flex items-baseline justify-between text-xs mb-1.5">
          <span className="text-slate-300">
            <strong className="text-white text-sm">
              {habit.windowTotal} {habit.unit}
            </strong>{' '}
            / {windowTarget} {habit.unit} ({habit.daysLogged} of {days} days)
          </span>
          <span className="font-semibold text-emerald-400">{habit.completionPct}%</span>
        </div>
        <div className="h-2 w-full rounded-full bg-slate-800 overflow-hidden">
          <div
            className="h-full rounded-full bg-emerald-500 transition-all"
            style={{ width: `${pctClamped}%` }}
          />
        </div>
      </div>

      {/* Last 7 Days Activity Strip */}
      <div>
        <p className="text-[11px] uppercase tracking-wider text-slate-500 mb-2">Last 7 Days</p>
        <div className="grid grid-cols-7 gap-1.5">
          {last7Days.map((day) => {
            const val = totalsByDay.get(day.iso) ?? 0;
            const logged = val > 0;
            return (
              <div
                key={day.iso}
                title={`${day.shortDate}: ${logged ? `${val} ${habit.unit}` : 'No log'}`}
                className={`rounded-lg py-2 px-1 text-center border text-xs transition-colors ${
                  logged
                    ? 'bg-emerald-500/20 border-emerald-500/40 text-emerald-200'
                    : 'bg-slate-950/60 border-slate-800 text-slate-500'
                }`}
              >
                <div className="text-[10px] uppercase">{day.dayLabel}</div>
                <div className="font-semibold mt-0.5 truncate">
                  {logged ? val : '·'}
                </div>
              </div>
            );
          })}
        </div>
      </div>

      {/* Inline Quick Log Form */}
      <form
        onSubmit={handleQuickLog}
        className="flex flex-wrap sm:flex-nowrap items-center gap-2 pt-2 border-t border-slate-800/80"
      >
        <div className="flex items-center flex-1 min-w-[110px] rounded-lg bg-slate-950 border border-slate-700 focus-within:border-emerald-500 overflow-hidden">
          <input
            type="number"
            step="0.1"
            min="0.1"
            value={logValue}
            onChange={(e) => setLogValue(e.target.value)}
            aria-label={`Log value for ${habit.name}`}
            className="w-full bg-transparent px-3 py-1.5 text-sm text-white focus:outline-none"
          />
          <span className="pr-3 text-xs text-slate-400 shrink-0">{habit.unit}</span>
        </div>

        <input
          type="date"
          value={logDate}
          onChange={(e) => setLogDate(e.target.value)}
          aria-label="Log date"
          className="rounded-lg bg-slate-950 border border-slate-700 px-2.5 py-1.5 text-xs text-slate-200 focus:outline-none focus:border-emerald-500"
        />

        <button
          type="submit"
          disabled={submitting}
          className="inline-flex items-center gap-1 rounded-lg bg-emerald-500 hover:bg-emerald-400 disabled:opacity-50 px-3.5 py-1.5 text-xs font-semibold text-slate-950 cursor-pointer shrink-0"
        >
          <Plus className="h-3.5 w-3.5" />
          {submitting ? '...' : 'Log'}
        </button>
      </form>

      {cardError && (
        <p className="text-xs text-rose-300 bg-rose-950/40 border border-rose-500/30 rounded-lg px-3 py-1.5">
          {cardError}
        </p>
      )}

      {/* Expandable Recent Logs */}
      {habit.recentLogs.length > 0 && (
        <div className="pt-1">
          <button
            type="button"
            onClick={() => setShowLogs((v) => !v)}
            className="inline-flex items-center gap-1 text-xs text-slate-400 hover:text-slate-200 cursor-pointer"
          >
            {showLogs ? <ChevronUp className="h-3.5 w-3.5" /> : <ChevronDown className="h-3.5 w-3.5" />}
            {showLogs ? 'Hide' : 'Show'} {habit.recentLogs.length} log
            {habit.recentLogs.length === 1 ? '' : 's'} in window
          </button>

          {showLogs && (
            <div className="mt-2 space-y-1.5 max-h-40 overflow-y-auto pr-1">
              {habit.recentLogs.map((log) => (
                <div
                  key={log.id}
                  className="flex items-center justify-between rounded-lg bg-slate-950/60 border border-slate-800/80 px-3 py-1.5 text-xs"
                >
                  <span className="text-slate-300">
                    <strong className="text-white">
                      {log.value} {habit.unit}
                    </strong>{' '}
                    · {formatShortDate(log.loggedDate)}
                  </span>
                  <button
                    type="button"
                    disabled={deletingLogId === log.id}
                    onClick={() => void handleDeleteLog(log.id)}
                    title="Delete log"
                    className="text-slate-500 hover:text-rose-400 disabled:opacity-40 p-1 cursor-pointer"
                  >
                    <Trash2 className="h-3.5 w-3.5" />
                  </button>
                </div>
              ))}
            </div>
          )}
        </div>
      )}
    </div>
  );
}

function SummaryTile({
  label,
  value,
  sub,
  icon,
}: {
  label: string;
  value: string;
  sub: string;
  icon: React.ReactNode;
}) {
  return (
    <div className="rounded-xl bg-slate-900/70 border border-slate-800 p-4">
      <div className="flex items-center justify-between">
        <span className="text-xs font-medium uppercase tracking-wider text-slate-400">{label}</span>
        {icon}
      </div>
      <p className="text-2xl font-bold text-white mt-2">{value}</p>
      <p className="text-xs text-slate-400 mt-0.5">{sub}</p>
    </div>
  );
}