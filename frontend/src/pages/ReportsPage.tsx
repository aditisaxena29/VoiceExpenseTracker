import { useCallback, useEffect, useState } from 'react';
import {
  AlertTriangle,
  Calendar,
  CheckCircle2,
  Clock,
  FileText,
  Loader2,
  Play,
  RefreshCw,
  Send,
} from 'lucide-react';
import { api } from '../lib/api';
import { formatDateTime, formatINR, formatShortDate } from '../lib/format';
import type { WeeklyReportItem } from '../types/api';

function formatWeekLabel(r: WeeklyReportItem): string {
  if (r.weekStart && r.weekEnd) {
    return `${formatShortDate(r.weekStart)} – ${formatShortDate(r.weekEnd)}`;
  }
  if (r.weekStart) return `Week of ${formatShortDate(r.weekStart)}`;
  if (r.createdAt) return formatDateTime(r.createdAt);
  return 'Weekly Digest';
}

export function ReportsPage() {
  const [reports, setReports] = useState<WeeklyReportItem[]>([]);
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [loading, setLoading] = useState(true);
  const [runningNow, setRunningNow] = useState(false);
  const [enqueuing, setEnqueuing] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);

  const loadReports = useCallback(async () => {
    setLoading(true);
    setError(null);
    try {
      const list = await api.getWeeklyReports(20);
      setReports(list);
      setSelectedId((prev) => (prev && list.some((r) => r.id === prev) ? prev : list[0]?.id ?? null));
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Failed to load weekly reports.');
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => {
    void loadReports();
  }, [loadReports]);

  async function handleRunNow() {
    setRunningNow(true);
    setError(null);
    setNotice(null);
    try {
      await api.runWeeklyReportNow();
      setNotice('Weekly digest generated and dispatched to your configured channels.');
      await loadReports();
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Could not run weekly report.');
    } finally {
      setRunningNow(false);
    }
  }

  async function handleEnqueue() {
    setEnqueuing(true);
    setError(null);
    setNotice(null);
    try {
      await api.enqueueWeeklyReport();
      setNotice('Weekly digest job enqueued in Hangfire. Refresh in ~15 seconds to view the saved report.');
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Could not enqueue weekly report.');
    } finally {
      setEnqueuing(false);
    }
  }

  const selected = reports.find((r) => r.id === selectedId) ?? reports[0] ?? null;

  return (
    <div className="space-y-6">
      {/* Header */}
      <div className="flex flex-col lg:flex-row lg:items-center lg:justify-between gap-4">
        <div>
          <h2 className="text-2xl font-bold tracking-tight text-white">Weekly Digest Archive</h2>
          <p className="text-sm text-slate-400 mt-0.5">
            AI coaching summaries generated every Sunday at 8:00 PM IST via Hangfire, Telegram, and Resend.
          </p>
        </div>

        <div className="flex flex-wrap items-center gap-2">
          <button
            type="button"
            disabled={runningNow || enqueuing}
            onClick={() => void handleRunNow()}
            className="inline-flex items-center gap-2 rounded-lg bg-emerald-500 hover:bg-emerald-400 disabled:opacity-50 px-3.5 py-2 text-xs font-semibold text-slate-950 transition-colors cursor-pointer"
          >
            {runningNow ? <Loader2 className="h-3.5 w-3.5 animate-spin" /> : <Play className="h-3.5 w-3.5" />}
            {runningNow ? 'Generating...' : 'Generate & Send Now'}
          </button>

          <button
            type="button"
            disabled={runningNow || enqueuing}
            onClick={() => void handleEnqueue()}
            className="inline-flex items-center gap-2 rounded-lg bg-slate-800 hover:bg-slate-700 disabled:opacity-50 border border-slate-700 px-3.5 py-2 text-xs font-medium text-slate-100 transition-colors cursor-pointer"
          >
            {enqueuing ? <Loader2 className="h-3.5 w-3.5 animate-spin" /> : <Send className="h-3.5 w-3.5" />}
            Queue in Hangfire
          </button>

          <button
            type="button"
            disabled={loading}
            onClick={() => void loadReports()}
            className="inline-flex items-center gap-1.5 rounded-lg bg-slate-800 hover:bg-slate-700 disabled:opacity-50 border border-slate-700 px-3 py-2 text-xs font-medium text-slate-100 cursor-pointer"
          >
            <RefreshCw className={`h-3.5 w-3.5 ${loading ? 'animate-spin' : ''}`} />
          </button>
        </div>
      </div>

      {/* Notices & Errors */}
      {notice && (
        <div className="rounded-xl border border-emerald-500/40 bg-emerald-950/30 p-3.5 flex items-center gap-2.5 text-sm text-emerald-200">
          <CheckCircle2 className="h-4 w-4 text-emerald-400 shrink-0" />
          <span>{notice}</span>
        </div>
      )}

      {error && (
        <div className="rounded-xl border border-rose-500/40 bg-rose-950/40 p-3.5 flex items-start gap-2.5 text-sm text-rose-200">
          <AlertTriangle className="h-4 w-4 text-rose-400 shrink-0 mt-0.5" />
          <span>{error}</span>
        </div>
      )}

      {/* Main Split View */}
      {loading && reports.length === 0 ? (
        <div className="grid grid-cols-1 lg:grid-cols-3 gap-6">
          <div className="h-72 rounded-xl bg-slate-900/70 border border-slate-800 animate-pulse" />
          <div className="lg:col-span-2 h-72 rounded-xl bg-slate-900/70 border border-slate-800 animate-pulse" />
        </div>
      ) : reports.length === 0 ? (
        <div className="rounded-xl bg-slate-900/70 border border-dashed border-slate-800 p-10 text-center space-y-3">
          <FileText className="h-8 w-8 text-slate-500 mx-auto" />
          <p className="text-sm font-medium text-slate-200">No weekly digests saved yet</p>
          <p className="text-xs text-slate-400 max-w-md mx-auto">
            Click <strong>Generate &amp; Send Now</strong> to run your first Gemini financial + habit review immediately, or wait for the Sunday 8:00 PM IST schedule.
          </p>
        </div>
      ) : (
        <div className="grid grid-cols-1 lg:grid-cols-3 gap-6">
          {/* Archive List */}
          <div className="rounded-xl bg-slate-900/70 border border-slate-800 p-3 space-y-2 max-h-[640px] overflow-y-auto">
            <p className="text-xs font-medium uppercase tracking-wider text-slate-400 px-2 pt-1 pb-2">
              Saved Digests ({reports.length})
            </p>
            {reports.map((rep) => {
              const active = selected?.id === rep.id;
              return (
                <button
                  key={rep.id}
                  type="button"
                  onClick={() => setSelectedId(rep.id)}
                  className={`w-full text-left rounded-xl p-3.5 border transition-colors cursor-pointer ${
                    active
                      ? 'bg-emerald-500/15 border-emerald-500/40'
                      : 'bg-slate-950/50 border-slate-800 hover:border-slate-700'
                  }`}
                >
                  <div className="flex items-center justify-between gap-2">
                    <span className="text-sm font-semibold text-white truncate">
                      {formatWeekLabel(rep)}
                    </span>
                    {rep.status && (
                      <span className="text-[10px] uppercase font-semibold px-2 py-0.5 rounded-full bg-slate-800 text-slate-300 border border-slate-700 shrink-0">
                        {rep.status}
                      </span>
                    )}
                  </div>

                  <div className="flex items-center justify-between gap-2 mt-1.5 text-xs text-slate-400">
                    <span className="truncate">
                      {rep.createdAt ? formatDateTime(rep.createdAt) : 'Saved report'}
                    </span>
                    {rep.totalSpent !== null && (
                      <span className="font-semibold text-emerald-400 shrink-0">
                        {formatINR(rep.totalSpent)}
                      </span>
                    )}
                  </div>
                </button>
              );
            })}
          </div>

          {/* Selected Digest Reader */}
          {selected && (
            <div className="lg:col-span-2 rounded-xl bg-slate-900/70 border border-slate-800 p-6 space-y-5">
              <div className="flex flex-wrap items-start justify-between gap-3 pb-4 border-b border-slate-800">
                <div>
                  <div className="flex items-center gap-2 text-xs text-emerald-400 font-medium">
                    <Calendar className="h-3.5 w-3.5" />
                    Weekly AI Coaching Digest
                  </div>
                  <h3 className="text-xl font-bold text-white mt-1">{formatWeekLabel(selected)}</h3>
                  {selected.createdAt && (
                    <p className="text-xs text-slate-400 mt-1 flex items-center gap-1.5">
                      <Clock className="h-3.5 w-3.5" />
                      Generated {formatDateTime(selected.createdAt)}
                      {selected.deliveryChannel ? ` · via ${selected.deliveryChannel}` : ''}
                    </p>
                  )}
                </div>

                {selected.totalSpent !== null && (
                  <div className="rounded-xl bg-slate-950/80 border border-slate-800 px-4 py-2.5 text-right">
                    <p className="text-[11px] uppercase tracking-wider text-slate-400">Weekly Spend</p>
                    <p className="text-lg font-bold text-white mt-0.5">
                      {formatINR(selected.totalSpent)}
                    </p>
                  </div>
                )}
              </div>

              <div className="rounded-xl bg-slate-950/60 border border-slate-800/80 p-5 text-sm text-slate-200 leading-relaxed whitespace-pre-line">
                {selected.summary}
              </div>

              {/* Raw Metadata Disclosure */}
              <details className="text-xs text-slate-400">
                <summary className="cursor-pointer hover:text-slate-200 select-none">
                  Inspect raw report record (JSON)
                </summary>
                <pre className="mt-2 rounded-xl bg-slate-950 border border-slate-800 p-3 text-[11px] font-mono text-slate-300 overflow-x-auto max-h-64">
                  {JSON.stringify(selected.raw, null, 2)}
                </pre>
              </details>
            </div>
          )}
        </div>
      )}
    </div>
  );
}