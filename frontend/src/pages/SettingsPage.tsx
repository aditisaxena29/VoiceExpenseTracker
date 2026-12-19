import { useCallback, useEffect, useState } from 'react';
import {
  AlertTriangle,
  CheckCircle2,
  Clock,
  Save,
  SlidersHorizontal,
} from 'lucide-react';
import { api } from '../lib/api';
import { formatINR } from '../lib/format';

const SPLIT_PRESETS = [
  { label: '50 / 30 / 20', desc: 'Balanced Classic', needs: 50, wants: 30, invest: 20 },
  { label: '60 / 20 / 20', desc: 'Higher Fixed Costs', needs: 60, wants: 20, invest: 20 },
  { label: '40 / 20 / 40', desc: 'Aggressive Saver', needs: 40, wants: 20, invest: 40 },
  { label: '50 / 15 / 35', desc: 'High Invest Focus', needs: 50, wants: 15, invest: 35 },
];

export function SettingsPage() {
  const [monthlyIncome, setMonthlyIncome] = useState<string>('100000');
  const [needsPct, setNeedsPct] = useState<number>(50);
  const [wantsPct, setWantsPct] = useState<number>(30);
  const [investPct, setInvestPct] = useState<number>(20);

  const [loading, setLoading] = useState(true);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [savedMsg, setSavedMsg] = useState<string | null>(null);

  const loadProfile = useCallback(async () => {
    setLoading(true);
    setError(null);
    try {
      const profile = await api.getBudgetProfile();
      setMonthlyIncome(String(profile.monthlyIncome));
      setNeedsPct(profile.needsPct);
      setWantsPct(profile.wantsPct);
      setInvestPct(profile.investPct);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Failed to load budget profile.');
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => {
    void loadProfile();
  }, [loadProfile]);

  const numericIncome = Math.max(0, Number(monthlyIncome) || 0);
  const totalPct = needsPct + wantsPct + investPct;
  const isValidSplit = totalPct === 100 && Number.isFinite(Number(monthlyIncome)) && Number(monthlyIncome) >= 0;

  async function handleSave(e: React.FormEvent) {
    e.preventDefault();
    if (!isValidSplit) {
      setError('Needs, Wants, and Investments must add up to exactly 100%.');
      return;
    }

    setSaving(true);
    setError(null);
    setSavedMsg(null);
    try {
      const updated = await api.updateBudgetProfile({
        monthlyIncome: Number(monthlyIncome),
        needsPct,
        wantsPct,
        investPct,
      });
      setMonthlyIncome(String(updated.monthlyIncome));
      setNeedsPct(updated.needsPct);
      setWantsPct(updated.wantsPct);
      setInvestPct(updated.investPct);
      setSavedMsg('Budget split saved. Your Overview gauges, Telegram /budget limits, and weekly AI reviews now use this rule.');
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Failed to save budget profile.');
    } finally {
      setSaving(false);
    }
  }

  return (
    <div className="space-y-6 max-w-4xl">
      <div>
        <h2 className="text-2xl font-bold tracking-tight text-white flex items-center gap-2">
          <SlidersHorizontal className="h-5 w-5 text-emerald-400" />
          Budget Rules &amp; Settings
        </h2>
        <p className="text-sm text-slate-400 mt-0.5">
          Customize your monthly income and bucket allocation split. Changes apply immediately across the dashboard, Telegram alerts, and weekly digests.
        </p>
      </div>

      {savedMsg && (
        <div className="rounded-xl border border-emerald-500/40 bg-emerald-950/30 p-3.5 flex items-center gap-2.5 text-sm text-emerald-200">
          <CheckCircle2 className="h-4 w-4 text-emerald-400 shrink-0" />
          <span>{savedMsg}</span>
        </div>
      )}

      {error && (
        <div className="rounded-xl border border-rose-500/40 bg-rose-950/40 p-3.5 flex items-start gap-2.5 text-sm text-rose-200">
          <AlertTriangle className="h-4 w-4 text-rose-400 shrink-0 mt-0.5" />
          <span>{error}</span>
        </div>
      )}

      {loading ? (
        <div className="h-80 rounded-xl bg-slate-900/70 border border-slate-800 animate-pulse" />
      ) : (
        <form
          onSubmit={handleSave}
          className="rounded-2xl bg-slate-900/70 border border-slate-800 p-6 space-y-6"
        >
          {/* Monthly Income */}
          <div>
            <label className="block text-xs font-medium uppercase tracking-wider text-slate-400 mb-2">
              Monthly Take-Home Income (INR)
            </label>
            <input
              type="number"
              min="0"
              step="500"
              value={monthlyIncome}
              onChange={(e) => {
                setMonthlyIncome(e.target.value);
                setSavedMsg(null);
              }}
              className="w-full sm:w-72 rounded-xl bg-slate-950 border border-slate-700 px-4 py-2.5 text-lg font-semibold text-white focus:outline-none focus:border-emerald-500"
            />
          </div>

          {/* Presets */}
          <div>
            <p className="text-xs font-medium uppercase tracking-wider text-slate-400 mb-2">
              Quick Presets
            </p>
            <div className="grid grid-cols-2 sm:grid-cols-4 gap-2.5">
              {SPLIT_PRESETS.map((p) => {
                const isSelected =
                  needsPct === p.needs && wantsPct === p.wants && investPct === p.invest;
                return (
                  <button
                    key={p.label}
                    type="button"
                    onClick={() => {
                      setNeedsPct(p.needs);
                      setWantsPct(p.wants);
                      setInvestPct(p.invest);
                      setSavedMsg(null);
                      setError(null);
                    }}
                    className={`rounded-xl p-3 text-left border transition-colors cursor-pointer ${
                      isSelected
                        ? 'bg-emerald-500/15 border-emerald-500/40 text-emerald-200'
                        : 'bg-slate-950/60 border-slate-800 text-slate-300 hover:border-slate-700'
                    }`}
                  >
                    <p className="text-sm font-semibold">{p.label}</p>
                    <p className="text-[11px] text-slate-400 mt-0.5">{p.desc}</p>
                  </button>
                );
              })}
            </div>
          </div>

          {/* Stacked Visual Bar */}
          <div>
            <div className="flex items-center justify-between text-xs mb-2">
              <span className="text-slate-400">Allocation Preview</span>
              <span
                className={`font-semibold px-2.5 py-0.5 rounded-full border ${
                  totalPct === 100
                    ? 'bg-emerald-500/15 text-emerald-300 border-emerald-500/30'
                    : 'bg-rose-500/15 text-rose-300 border-rose-500/40'
                }`}
              >
                Total: {totalPct}% {totalPct === 100 ? '✓' : '(must equal 100%)'}
              </span>
            </div>
            <div className="h-3 w-full rounded-full bg-slate-800 overflow-hidden flex">
              <div
                className="bg-emerald-500 transition-all"
                style={{ width: `${Math.min(100, needsPct)}%` }}
              />
              <div
                className="bg-amber-500 transition-all"
                style={{ width: `${Math.min(100, wantsPct)}%` }}
              />
              <div
                className="bg-sky-500 transition-all"
                style={{ width: `${Math.min(100, investPct)}%` }}
              />
            </div>
          </div>

          {/* Sliders */}
          <div className="grid grid-cols-1 md:grid-cols-3 gap-4">
            <BucketSlider
              label="Needs"
              hint="Rent, groceries, bills"
              accent="text-emerald-400"
              value={needsPct}
              rupees={(numericIncome * needsPct) / 100}
              onChange={(v) => {
                setNeedsPct(v);
                setSavedMsg(null);
              }}
            />
            <BucketSlider
              label="Wants"
              hint="Dining, Swiggy, leisure"
              accent="text-amber-400"
              value={wantsPct}
              rupees={(numericIncome * wantsPct) / 100}
              onChange={(v) => {
                setWantsPct(v);
                setSavedMsg(null);
              }}
            />
            <BucketSlider
              label="Investments"
              hint="SIPs, savings, index funds"
              accent="text-sky-400"
              value={investPct}
              rupees={(numericIncome * investPct) / 100}
              onChange={(v) => {
                setInvestPct(v);
                setSavedMsg(null);
              }}
            />
          </div>

          <div className="flex items-center justify-end pt-2 border-t border-slate-800">
            <button
              type="submit"
              disabled={saving || !isValidSplit}
              className="inline-flex items-center gap-2 rounded-xl bg-emerald-500 hover:bg-emerald-400 disabled:opacity-40 px-5 py-2.5 text-sm font-semibold text-slate-950 transition-colors cursor-pointer"
            >
              <Save className="h-4 w-4" />
              {saving ? 'Saving...' : 'Save Budget Profile'}
            </button>
          </div>
        </form>
      )}

      {/* Automation Info Card */}
      <div className="rounded-xl bg-slate-900/50 border border-slate-800 p-5 flex items-start gap-3">
        <Clock className="h-5 w-5 text-sky-400 shrink-0 mt-0.5" />
        <div className="text-xs text-slate-400 space-y-1">
          <p className="text-sm font-semibold text-slate-200">Automated Weekly Schedule</p>
          <p>
            Hangfire runs the recurring <code className="text-emerald-300">weekly-digest</code> job every{' '}
            <strong className="text-slate-200">Sunday at 8:00 PM IST</strong> (cron{' '}
            <code className="text-slate-300">0 20 * * 0</code>), using your active split above to generate Gemini coaching insights via Telegram and Resend email.
          </p>
        </div>
      </div>
    </div>
  );
}

function BucketSlider({
  label,
  hint,
  accent,
  value,
  rupees,
  onChange,
}: {
  label: string;
  hint: string;
  accent: string;
  value: number;
  rupees: number;
  onChange: (next: number) => void;
}) {
  return (
    <div className="rounded-xl bg-slate-950/70 border border-slate-800 p-4 space-y-3">
      <div className="flex items-center justify-between">
        <div>
          <p className={`text-sm font-semibold ${accent}`}>{label}</p>
          <p className="text-[11px] text-slate-500">{hint}</p>
        </div>
        <div className="flex items-center gap-1">
          <input
            type="number"
            min={0}
            max={100}
            value={value}
            onChange={(e) => onChange(Math.max(0, Math.min(100, Number(e.target.value) || 0)))}
            className="w-16 rounded-lg bg-slate-900 border border-slate-700 px-2 py-1 text-right text-sm font-semibold text-white focus:outline-none focus:border-emerald-500"
          />
          <span className="text-xs text-slate-400">%</span>
        </div>
      </div>

      <input
        type="range"
        min={0}
        max={100}
        value={value}
        onChange={(e) => onChange(Number(e.target.value))}
        className="w-full accent-emerald-500 cursor-pointer"
      />

      <p className="text-xs text-slate-400">
        Monthly target: <strong className="text-white">{formatINR(rupees)}</strong>
      </p>
    </div>
  );
}