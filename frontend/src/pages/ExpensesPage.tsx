import { useCallback, useEffect, useState } from 'react';
import {
  AlertTriangle,
  ChevronLeft,
  ChevronRight,
  Mic,
  Pencil,
  RefreshCw,
  Search,
  Trash2,
  X,
} from 'lucide-react';
import { EditExpenseModal } from '../components/EditExpenseModal';
import { VoiceUploadPanel } from '../components/VoiceUploadPanel';
import { api } from '../lib/api';
import { formatDateTime, formatINR } from '../lib/format';
import type { ExpenseItemDto, PagedExpensesResponse } from '../types/api';

const PAGE_SIZE = 20;

const BUCKET_OPTIONS = [
  { value: '', label: 'All Buckets' },
  { value: 'needs', label: 'Needs' },
  { value: 'wants', label: 'Wants' },
  { value: 'invest', label: 'Invest' },
];

const BUCKET_BADGE: Record<string, string> = {
  needs: 'bg-emerald-500/15 text-emerald-300 border-emerald-500/30',
  wants: 'bg-amber-500/15 text-amber-300 border-amber-500/30',
  invest: 'bg-sky-500/15 text-sky-300 border-sky-500/30',
};

export function ExpensesPage() {
  const [bucket, setBucket] = useState('');
  const [searchInput, setSearchInput] = useState('');
  const [debouncedSearch, setDebouncedSearch] = useState('');
  const [fromDate, setFromDate] = useState('');
  const [toDate, setToDate] = useState('');
  const [offset, setOffset] = useState(0);

  const [data, setData] = useState<PagedExpensesResponse | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);

  const [showVoicePanel, setShowVoicePanel] = useState(false);
  const [editing, setEditing] = useState<ExpenseItemDto | null>(null);
  const [confirmDeleteId, setConfirmDeleteId] = useState<string | null>(null);
  const [deletingId, setDeletingId] = useState<string | null>(null);

  useEffect(() => {
    const id = window.setTimeout(() => {
      setDebouncedSearch(searchInput.trim());
      setOffset(0);
    }, 300);
    return () => window.clearTimeout(id);
  }, [searchInput]);

  const loadExpenses = useCallback(async () => {
    setLoading(true);
    setError(null);
    try {
      const res = await api.getExpenses({
        bucket: bucket || undefined,
        search: debouncedSearch || undefined,
        from: fromDate || undefined,
        to: toDate || undefined,
        limit: PAGE_SIZE,
        offset,
      });
      setData(res);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Failed to load expenses.');
    } finally {
      setLoading(false);
    }
  }, [bucket, debouncedSearch, fromDate, toDate, offset]);

  useEffect(() => {
    void loadExpenses();
  }, [loadExpenses]);

  const hasActiveFilters = Boolean(bucket || searchInput || fromDate || toDate);

  function resetFilters() {
    setBucket('');
    setSearchInput('');
    setDebouncedSearch('');
    setFromDate('');
    setToDate('');
    setOffset(0);
  }

  async function handleDelete(id: string) {
    setDeletingId(id);
    setError(null);
    try {
      await api.deleteExpense(id);
      setConfirmDeleteId(null);
      await loadExpenses();
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Failed to delete expense.');
    } finally {
      setDeletingId(null);
    }
  }

  const totalCount = data?.totalCount ?? 0;
  const startIdx = totalCount === 0 ? 0 : offset + 1;
  const endIdx = Math.min(offset + PAGE_SIZE, totalCount);
  const hasPrev = offset > 0;
  const hasNext = offset + PAGE_SIZE < totalCount;

  return (
    <div className="space-y-6">
      {/* Header */}
      <div className="flex flex-col sm:flex-row sm:items-center sm:justify-between gap-4">
        <div>
          <h2 className="text-2xl font-bold tracking-tight text-white">Expense Ledger</h2>
          <p className="text-sm text-slate-400 mt-0.5">
            Search, filter, edit, or log new voice expenses directly from the browser.
          </p>
        </div>

        <div className="flex items-center gap-2.5">
          <button
            type="button"
            onClick={() => setShowVoicePanel((v) => !v)}
            className={`inline-flex items-center gap-2 rounded-lg px-3.5 py-2 text-sm font-semibold transition-colors cursor-pointer ${
              showVoicePanel
                ? 'bg-emerald-500/20 text-emerald-300 border border-emerald-500/40'
                : 'bg-emerald-500 hover:bg-emerald-400 text-slate-950'
            }`}
          >
            <Mic className="h-4 w-4" />
            {showVoicePanel ? 'Hide Voice Logger' : 'Log via Voice'}
          </button>

          <button
            type="button"
            onClick={() => void loadExpenses()}
            disabled={loading}
            className="inline-flex items-center gap-2 rounded-lg bg-slate-800 hover:bg-slate-700 disabled:opacity-50 border border-slate-700 px-3.5 py-2 text-sm font-medium text-slate-100 cursor-pointer"
          >
            <RefreshCw className={`h-4 w-4 ${loading ? 'animate-spin' : ''}`} />
            Refresh
          </button>
        </div>
      </div>

      {/* Collapsible Browser Voice Upload / Recorder */}
      {showVoicePanel && (
        <VoiceUploadPanel
          onIngested={() => {
            setOffset(0);
            void loadExpenses();
          }}
        />
      )}

      {/* Filter Bar */}
      <div className="rounded-xl bg-slate-900/70 border border-slate-800 p-4 space-y-3">
        <div className="flex flex-col lg:flex-row gap-3">
          {/* Search */}
          <div className="relative flex-1">
            <Search className="h-4 w-4 text-slate-500 absolute left-3 top-1/2 -translate-y-1/2" />
            <input
              type="text"
              value={searchInput}
              onChange={(e) => setSearchInput(e.target.value)}
              placeholder="Search merchant, category, or description..."
              className="w-full rounded-lg bg-slate-950 border border-slate-700 pl-9 pr-3 py-2 text-sm text-white placeholder:text-slate-500 focus:outline-none focus:border-emerald-500"
            />
          </div>

          {/* Date Range */}
          <div className="flex flex-wrap sm:flex-nowrap items-center gap-2">
            <input
              type="date"
              value={fromDate}
              onChange={(e) => {
                setFromDate(e.target.value);
                setOffset(0);
              }}
              aria-label="From date"
              className="rounded-lg bg-slate-950 border border-slate-700 px-3 py-2 text-sm text-slate-100 focus:outline-none focus:border-emerald-500"
            />
            <span className="text-xs text-slate-500">to</span>
            <input
              type="date"
              value={toDate}
              onChange={(e) => {
                setToDate(e.target.value);
                setOffset(0);
              }}
              aria-label="To date"
              className="rounded-lg bg-slate-950 border border-slate-700 px-3 py-2 text-sm text-slate-100 focus:outline-none focus:border-emerald-500"
            />
          </div>
        </div>

        <div className="flex flex-wrap items-center justify-between gap-3 pt-1">
          {/* Bucket Pills */}
          <div className="flex flex-wrap items-center gap-1.5">
            {BUCKET_OPTIONS.map((opt) => (
              <button
                key={opt.value || 'all'}
                type="button"
                onClick={() => {
                  setBucket(opt.value);
                  setOffset(0);
                }}
                className={`px-3 py-1.5 rounded-lg text-xs font-medium border transition-colors cursor-pointer ${
                  bucket === opt.value
                    ? 'bg-emerald-500/15 text-emerald-300 border-emerald-500/40'
                    : 'bg-slate-950/60 text-slate-400 border-slate-800 hover:text-slate-100'
                }`}
              >
                {opt.label}
              </button>
            ))}

            {hasActiveFilters && (
              <button
                type="button"
                onClick={resetFilters}
                className="inline-flex items-center gap-1 px-2.5 py-1.5 rounded-lg text-xs text-slate-400 hover:text-white cursor-pointer"
              >
                <X className="h-3.5 w-3.5" />
                Reset
              </button>
            )}
          </div>

          {/* Filtered Summary Pill */}
          {data && (
            <div className="text-xs text-slate-400">
              <span className="font-semibold text-white">{data.totalCount}</span> matching · Subtotal{' '}
              <span className="font-semibold text-emerald-400">
                {formatINR(data.filteredTotal)}
              </span>
            </div>
          )}
        </div>
      </div>

      {/* Error Banner */}
      {error && (
        <div className="rounded-xl border border-rose-500/40 bg-rose-950/40 p-4 flex items-start gap-3 text-rose-200 text-sm">
          <AlertTriangle className="h-5 w-5 text-rose-400 shrink-0 mt-0.5" />
          <span>{error}</span>
        </div>
      )}

      {/* Table */}
      <div className="rounded-xl bg-slate-900/70 border border-slate-800 overflow-hidden">
        <div className="overflow-x-auto">
          <table className="w-full text-left border-collapse">
            <thead>
              <tr className="border-b border-slate-800 bg-slate-950/60 text-xs uppercase tracking-wider text-slate-400">
                <th className="py-3 px-4 font-medium">Date</th>
                <th className="py-3 px-4 font-medium">Merchant / Note</th>
                <th className="py-3 px-4 font-medium">Category</th>
                <th className="py-3 px-4 font-medium">Bucket</th>
                <th className="py-3 px-4 font-medium text-right">Amount</th>
                <th className="py-3 px-4 font-medium text-right">Actions</th>
              </tr>
            </thead>
            <tbody className="divide-y divide-slate-800/80 text-sm">
              {loading && !data ? (
                <tr>
                  <td colSpan={6} className="py-12 text-center text-slate-500">
                    Loading expenses...
                  </td>
                </tr>
              ) : data && data.items.length === 0 ? (
                <tr>
                  <td colSpan={6} className="py-12 text-center text-slate-500">
                    No expenses match your current filters.
                  </td>
                </tr>
              ) : (
                data?.items.map((tx) => {
                  const badge = BUCKET_BADGE[tx.bucket.toLowerCase()] ?? BUCKET_BADGE.wants;
                  const isConfirming = confirmDeleteId === tx.id;
                  const isDeleting = deletingId === tx.id;

                  return (
                    <tr key={tx.id} className="hover:bg-slate-800/40 transition-colors">
                      <td className="py-3 px-4 text-xs text-slate-400 whitespace-nowrap">
                        {formatDateTime(tx.occurredAt)}
                      </td>
                      <td className="py-3 px-4">
                        <div className="font-medium text-slate-100">
                          {tx.merchant || tx.description || tx.category}
                        </div>
                        {tx.merchant && tx.description && (
                          <div className="text-xs text-slate-400 mt-0.5">{tx.description}</div>
                        )}
                      </td>
                      <td className="py-3 px-4 text-slate-300 whitespace-nowrap">{tx.category}</td>
                      <td className="py-3 px-4 whitespace-nowrap">
                        <span
                          className={`inline-block text-[11px] font-medium px-2.5 py-0.5 rounded-full border capitalize ${badge}`}
                        >
                          {tx.bucket}
                        </span>
                      </td>
                      <td className="py-3 px-4 text-right font-semibold text-white whitespace-nowrap">
                        {formatINR(tx.amount)}
                      </td>
                      <td className="py-3 px-4 text-right whitespace-nowrap">
                        {isConfirming ? (
                          <div className="inline-flex items-center gap-1.5">
                            <button
                              type="button"
                              disabled={isDeleting}
                              onClick={() => void handleDelete(tx.id)}
                              className="rounded-md bg-rose-500 hover:bg-rose-400 disabled:opacity-50 px-2.5 py-1 text-xs font-semibold text-white cursor-pointer"
                            >
                              {isDeleting ? '...' : 'Confirm'}
                            </button>
                            <button
                              type="button"
                              onClick={() => setConfirmDeleteId(null)}
                              className="rounded-md bg-slate-800 hover:bg-slate-700 px-2 py-1 text-xs text-slate-300 cursor-pointer"
                            >
                              Cancel
                            </button>
                          </div>
                        ) : (
                          <div className="inline-flex items-center gap-1">
                            <button
                              type="button"
                              onClick={() => setEditing(tx)}
                              title="Edit expense"
                              className="p-1.5 rounded-lg text-slate-400 hover:text-emerald-300 hover:bg-slate-800 cursor-pointer"
                            >
                              <Pencil className="h-4 w-4" />
                            </button>
                            <button
                              type="button"
                              onClick={() => setConfirmDeleteId(tx.id)}
                              title="Delete expense"
                              className="p-1.5 rounded-lg text-slate-400 hover:text-rose-400 hover:bg-slate-800 cursor-pointer"
                            >
                              <Trash2 className="h-4 w-4" />
                            </button>
                          </div>
                        )}
                      </td>
                    </tr>
                  );
                })
              )}
            </tbody>
          </table>
        </div>

        {/* Pagination Footer */}
        {data && totalCount > 0 && (
          <div className="flex items-center justify-between px-4 py-3 border-t border-slate-800 bg-slate-950/40 text-xs text-slate-400">
            <span>
              Showing <strong className="text-slate-200">{startIdx}</strong>–
              <strong className="text-slate-200">{endIdx}</strong> of{' '}
              <strong className="text-slate-200">{totalCount}</strong>
            </span>

            <div className="flex items-center gap-2">
              <button
                type="button"
                disabled={!hasPrev}
                onClick={() => setOffset((o) => Math.max(0, o - PAGE_SIZE))}
                className="inline-flex items-center gap-1 rounded-lg bg-slate-800 hover:bg-slate-700 disabled:opacity-40 px-2.5 py-1.5 text-slate-200 cursor-pointer"
              >
                <ChevronLeft className="h-3.5 w-3.5" />
                Prev
              </button>
              <button
                type="button"
                disabled={!hasNext}
                onClick={() => setOffset((o) => o + PAGE_SIZE)}
                className="inline-flex items-center gap-1 rounded-lg bg-slate-800 hover:bg-slate-700 disabled:opacity-40 px-2.5 py-1.5 text-slate-200 cursor-pointer"
              >
                Next
                <ChevronRight className="h-3.5 w-3.5" />
              </button>
            </div>
          </div>
        )}
      </div>

      {/* Edit Modal */}
      {editing && (
        <EditExpenseModal
          expense={editing}
          onClose={() => setEditing(null)}
          onSaved={() => {
            setEditing(null);
            void loadExpenses();
          }}
        />
      )}
    </div>
  );
}