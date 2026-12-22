import { useCallback, useEffect, useMemo, useState } from 'react';
import type { FormEvent } from 'react';
import {
  AlertTriangle,
  Check,
  CheckCircle2,
  Clock,
  Copy,
  ExternalLink,
  Loader2,
  RefreshCw,
  Save,
  Send,
  SlidersHorizontal,
  Trash2,
  Unlink,
  User,
} from 'lucide-react';
import { api } from '../lib/api';
import { formatINR } from '../lib/format';
import type {
  GeneratedTelegramLinkCode,
  TelegramLinkStatus,
  UserProfileResponse,
} from '../types/api';

const SPLIT_PRESETS = [
  { label: '50 / 30 / 20', desc: 'Balanced Classic', needs: 50, wants: 30, invest: 20 },
  { label: '60 / 20 / 20', desc: 'Higher Fixed Costs', needs: 60, wants: 20, invest: 20 },
  { label: '40 / 20 / 40', desc: 'Aggressive Saver', needs: 40, wants: 20, invest: 40 },
  { label: '50 / 15 / 35', desc: 'High Invest Focus', needs: 50, wants: 15, invest: 35 },
];

const COMMON_TIMEZONES = [
  'Asia/Kolkata',
  'UTC',
  'Asia/Dubai',
  'Asia/Singapore',
  'Europe/London',
  'Europe/Berlin',
  'America/New_York',
  'America/Chicago',
  'America/Denver',
  'America/Los_Angeles',
  'Australia/Sydney',
];

function formatCountdown(msRemaining: number): string {
  const totalSeconds = Math.max(0, Math.floor(msRemaining / 1000));
  const mins = Math.floor(totalSeconds / 60);
  const secs = totalSeconds % 60;
  return `${mins}:${String(secs).padStart(2, '0')}`;
}

export function SettingsPage() {
  // Profile & Telegram state
  const [profile, setProfile] = useState<UserProfileResponse | null>(null);
  const [displayName, setDisplayName] = useState('');
  const [timezone, setTimezone] = useState('Asia/Kolkata');
  const [weeklyDigestEnabled, setWeeklyDigestEnabled] = useState(true);
  const [savingProfile, setSavingProfile] = useState(false);
  const [profileMsg, setProfileMsg] = useState<string | null>(null);
  const [profileError, setProfileError] = useState<string | null>(null);

  const [telegramStatus, setTelegramStatus] = useState<TelegramLinkStatus>({
    linked: false,
    username: null,
  });
  const [linkCode, setLinkCode] = useState<GeneratedTelegramLinkCode | null>(null);
  const [nowMs, setNowMs] = useState(() => Date.now());
  const [generatingCode, setGeneratingCode] = useState(false);
  const [checkingStatus, setCheckingStatus] = useState(false);
  const [unlinking, setUnlinking] = useState(false);
  const [copied, setCopied] = useState(false);
  const [telegramMsg, setTelegramMsg] = useState<string | null>(null);
  const [telegramError, setTelegramError] = useState<string | null>(null);

  // Budget state
  const [monthlyIncome, setMonthlyIncome] = useState<string>('0');
  const [needsPct, setNeedsPct] = useState<number>(50);
  const [wantsPct, setWantsPct] = useState<number>(30);
  const [investPct, setInvestPct] = useState<number>(20);
  const [savingBudget, setSavingBudget] = useState(false);
  const [budgetError, setBudgetError] = useState<string | null>(null);
  const [savedMsg, setSavedMsg] = useState<string | null>(null);

  // Reset data state
  const [clearConfirmOpen, setClearConfirmOpen] = useState(false);
  const [clearConfirmText, setClearConfirmText] = useState('');
  const [clearingData, setClearingData] = useState(false);
  const [dangerError, setDangerError] = useState<string | null>(null);

  const [loading, setLoading] = useState(true);

  const loadAll = useCallback(async () => {
    setLoading(true);
    setBudgetError(null);
    setProfileError(null);
    try {
      const [budgetData, profileData, tgStatus] = await Promise.all([
        api.getBudgetProfile(),
        api.getProfile(),
        api.getTelegramStatus(),
      ]);

      setMonthlyIncome(String(budgetData.monthlyIncome));
      setNeedsPct(budgetData.needsPct);
      setWantsPct(budgetData.wantsPct);
      setInvestPct(budgetData.investPct);

      setProfile(profileData);
      setDisplayName(profileData.displayName);
      setTimezone(profileData.timezone);
      setWeeklyDigestEnabled(profileData.weeklyDigestEnabled);
      setTelegramStatus(tgStatus);
    } catch (err) {
      const msg = err instanceof Error ? err.message : 'Failed to load settings.';
      setBudgetError(msg);
      setProfileError(msg);
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => {
    void loadAll();
  }, [loadAll]);

  const expiresAtMs = useMemo(
    () => (linkCode ? new Date(linkCode.expiresAt).getTime() : 0),
    [linkCode],
  );
  const msRemaining = linkCode ? Math.max(0, expiresAtMs - nowMs) : 0;
  const codeExpired = Boolean(linkCode) && msRemaining === 0;

  // Countdown tick while a link code is displayed
  useEffect(() => {
    if (!linkCode || telegramStatus.linked) return;
    setNowMs(Date.now());
    const id = window.setInterval(() => setNowMs(Date.now()), 1000);
    return () => window.clearInterval(id);
  }, [linkCode, telegramStatus.linked]);

  // Poll Telegram status gently while a valid link code is open
  useEffect(() => {
    if (!linkCode || telegramStatus.linked || codeExpired) return;
    const id = window.setInterval(() => {
      void api
        .getTelegramStatus()
        .then((status) => {
          if (status.linked) {
            setTelegramStatus(status);
            setLinkCode(null);
            setTelegramMsg(
              status.username
                ? `Telegram connected as @${status.username}.`
                : 'Telegram connected successfully.',
            );
            setProfile((prev) =>
              prev
                ? { ...prev, telegramLinked: true, telegramUsername: status.username }
                : prev,
            );
          }
        })
        .catch(() => {
          // Ignore transient poll errors; user can still click Refresh
        });
    }, 4000);

    return () => window.clearInterval(id);
  }, [linkCode, telegramStatus.linked, codeExpired]);

  const timezoneOptions = useMemo(() => {
    const base = [...COMMON_TIMEZONES];
    if (timezone && !base.includes(timezone)) {
      base.unshift(timezone);
    }
    return base;
  }, [timezone]);

  async function handleSaveProfile(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
    const trimmedName = displayName.trim();
    if (!trimmedName) {
      setProfileError('Display name cannot be empty.');
      return;
    }

    setSavingProfile(true);
    setProfileError(null);
    setProfileMsg(null);
    try {
      const updated = await api.updateProfile({
        displayName: trimmedName,
        timezone,
        weeklyDigestEnabled,
      });
      setProfile(updated);
      setDisplayName(updated.displayName);
      setTimezone(updated.timezone);
      setWeeklyDigestEnabled(updated.weeklyDigestEnabled);
      setProfileMsg('Account preferences saved.');
    } catch (err) {
      setProfileError(err instanceof Error ? err.message : 'Failed to save preferences.');
    } finally {
      setSavingProfile(false);
    }
  }

  async function handleGenerateLinkCode() {
    setGeneratingCode(true);
    setTelegramError(null);
    setTelegramMsg(null);
    setCopied(false);
    try {
      const generated = await api.createTelegramLinkCode();
      setLinkCode(generated);
      setNowMs(Date.now());
    } catch (err) {
      setTelegramError(
        err instanceof Error ? err.message : 'Failed to generate Telegram link code.',
      );
    } finally {
      setGeneratingCode(false);
    }
  }

  async function handleCheckTelegramStatus() {
    setCheckingStatus(true);
    setTelegramError(null);
    try {
      const status = await api.getTelegramStatus();
      setTelegramStatus(status);
      if (status.linked) {
        setLinkCode(null);
        setTelegramMsg(
          status.username
            ? `Telegram connected as @${status.username}.`
            : 'Telegram connected successfully.',
        );
      }
      setProfile((prev) =>
        prev
          ? { ...prev, telegramLinked: status.linked, telegramUsername: status.username }
          : prev,
      );
    } catch (err) {
      setTelegramError(
        err instanceof Error ? err.message : 'Failed to check Telegram status.',
      );
    } finally {
      setCheckingStatus(false);
    }
  }

  async function handleCopyLinkCommand() {
    if (!linkCode) return;
    try {
      await navigator.clipboard.writeText(`/link ${linkCode.code}`);
      setCopied(true);
      window.setTimeout(() => setCopied(false), 2000);
    } catch {
      setTelegramError('Could not copy automatically. Please copy the command manually.');
    }
  }

  async function handleUnlinkTelegram() {
    setUnlinking(true);
    setTelegramError(null);
    setTelegramMsg(null);
    try {
      await api.unlinkTelegram();
      setTelegramStatus({ linked: false, username: null });
      setLinkCode(null);
      setTelegramMsg('Telegram disconnected from your account.');
      setProfile((prev) =>
        prev ? { ...prev, telegramLinked: false, telegramUsername: null } : prev,
      );
    } catch (err) {
      setTelegramError(
        err instanceof Error ? err.message : 'Failed to disconnect Telegram.',
      );
    } finally {
      setUnlinking(false);
    }
  }

  const numericIncome = Math.max(0, Number(monthlyIncome) || 0);
  const totalPct = needsPct + wantsPct + investPct;
  const isValidSplit =
    totalPct === 100 && Number.isFinite(Number(monthlyIncome)) && Number(monthlyIncome) >= 0;

  async function handleSaveBudget(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
    if (!isValidSplit) {
      setBudgetError('Needs, Wants, and Investments must add up to exactly 100%.');
      return;
    }

    setSavingBudget(true);
    setBudgetError(null);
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
      setSavedMsg(
        'Budget split saved. Your Overview gauges, Telegram /budget limits, and weekly AI digests now use this rule.',
      );
    } catch (err) {
      setBudgetError(err instanceof Error ? err.message : 'Failed to save budget profile.');
    } finally {
      setSavingBudget(false);
    }
  }

  async function handleClearAccountData() {
    if (clearConfirmText.trim().toUpperCase() !== 'DELETE') return;
    setClearingData(true);
    setDangerError(null);
    try {
      await api.clearAccountData();
      setLinkCode(null);
      setClearConfirmOpen(false);
      setClearConfirmText('');
      setTelegramMsg('All LedgerMate data cleared and Telegram disconnected.');
      setSavedMsg(null);
      setProfileMsg(null);
      await loadAll();
    } catch (err) {
      setDangerError(err instanceof Error ? err.message : 'Failed to clear account data.');
    } finally {
      setClearingData(false);
    }
  }

  return (
    <div className="space-y-6 max-w-4xl">
      <div>
        <h2 className="text-2xl font-bold tracking-tight text-white flex items-center gap-2">
          <SlidersHorizontal className="h-5 w-5 text-emerald-400" />
          Account, Telegram &amp; Budget Settings
        </h2>
        <p className="text-sm text-slate-400 mt-0.5">
          Link your Telegram bot, configure weekly digest delivery, and customize your monthly budget split.
        </p>
      </div>

      {loading ? (
        <div className="space-y-4">
          <div className="h-44 rounded-2xl bg-slate-900/70 border border-slate-800 animate-pulse" />
          <div className="h-80 rounded-2xl bg-slate-900/70 border border-slate-800 animate-pulse" />
        </div>
      ) : (
        <>
          {/* Connect Telegram Card */}
          <section className="rounded-2xl bg-slate-900/70 border border-slate-800 p-6 space-y-4">
            <div className="flex flex-col sm:flex-row sm:items-center sm:justify-between gap-3">
              <div className="flex items-start gap-3">
                <div className="flex h-10 w-10 shrink-0 items-center justify-center rounded-xl bg-sky-500/15 border border-sky-500/30 text-sky-400">
                  <Send className="h-5 w-5" />
                </div>
                <div>
                  <h3 className="text-base font-semibold text-white">Telegram Bot Link</h3>
                  <p className="text-xs text-slate-400 mt-0.5">
                    Log expenses and habits by voice note, run <code>/ask</code> queries, and receive Sunday digests in Telegram.
                  </p>
                </div>
              </div>

              <span
                className={`inline-flex items-center gap-1.5 self-start sm:self-center rounded-full px-3 py-1 text-xs font-medium border ${
                  telegramStatus.linked
                    ? 'bg-emerald-500/15 text-emerald-300 border-emerald-500/30'
                    : 'bg-slate-800 text-slate-300 border-slate-700'
                }`}
              >
                <span
                  className={`h-2 w-2 rounded-full ${
                    telegramStatus.linked ? 'bg-emerald-400' : 'bg-slate-500'
                  }`}
                />
                {telegramStatus.linked
                  ? telegramStatus.username
                    ? `Connected (@${telegramStatus.username})`
                    : 'Connected'
                  : 'Not connected'}
              </span>
            </div>

            {telegramMsg && (
              <div className="rounded-xl border border-emerald-500/40 bg-emerald-950/30 p-3 flex items-center gap-2 text-xs text-emerald-200">
                <CheckCircle2 className="h-4 w-4 text-emerald-400 shrink-0" />
                <span>{telegramMsg}</span>
              </div>
            )}

            {telegramError && (
              <div className="rounded-xl border border-rose-500/40 bg-rose-950/40 p-3 flex items-start gap-2 text-xs text-rose-200">
                <AlertTriangle className="h-4 w-4 text-rose-400 shrink-0 mt-0.5" />
                <span>{telegramError}</span>
              </div>
            )}

            {telegramStatus.linked ? (
              <div className="flex flex-wrap items-center justify-between gap-3 rounded-xl bg-slate-950/70 border border-slate-800 p-4">
                <p className="text-xs text-slate-300">
                  Your private chat with the bot is linked to{' '}
                  <strong className="text-white">{profile?.email ?? 'this account'}</strong>. Send{' '}
                  <code className="text-emerald-300">/help</code> in Telegram for commands.
                </p>
                <button
                  type="button"
                  onClick={() => void handleUnlinkTelegram()}
                  disabled={unlinking}
                  className="inline-flex items-center gap-2 rounded-lg border border-rose-500/40 bg-rose-500/10 hover:bg-rose-500/20 px-3.5 py-2 text-xs font-semibold text-rose-200 disabled:opacity-50 cursor-pointer"
                >
                  {unlinking ? (
                    <Loader2 className="h-3.5 w-3.5 animate-spin" />
                  ) : (
                    <Unlink className="h-3.5 w-3.5" />
                  )}
                  Disconnect Telegram
                </button>
              </div>
            ) : (
              <div className="space-y-4">
                <div className="flex flex-wrap items-center gap-2.5">
                  <button
                    type="button"
                    onClick={() => void handleGenerateLinkCode()}
                    disabled={generatingCode}
                    className="inline-flex items-center gap-2 rounded-xl bg-sky-500 hover:bg-sky-400 disabled:opacity-50 px-4 py-2 text-xs font-semibold text-slate-950 transition-colors cursor-pointer"
                  >
                    {generatingCode ? (
                      <Loader2 className="h-3.5 w-3.5 animate-spin" />
                    ) : (
                      <Send className="h-3.5 w-3.5" />
                    )}
                    {linkCode ? 'Generate Fresh Code' : 'Connect Telegram'}
                  </button>

                  <button
                    type="button"
                    onClick={() => void handleCheckTelegramStatus()}
                    disabled={checkingStatus}
                    className="inline-flex items-center gap-1.5 rounded-xl border border-slate-700 bg-slate-950/70 hover:bg-slate-800 px-3.5 py-2 text-xs font-medium text-slate-200 disabled:opacity-50 cursor-pointer"
                  >
                    <RefreshCw className={`h-3.5 w-3.5 ${checkingStatus ? 'animate-spin' : ''}`} />
                    Refresh Status
                  </button>
                </div>

                {linkCode && (
                  <div className="rounded-xl bg-slate-950/80 border border-sky-500/30 p-4 space-y-3">
                    <div className="flex flex-wrap items-center justify-between gap-2">
                      <p className="text-xs font-semibold text-sky-300">
                        {codeExpired
                          ? 'This code has expired — generate a fresh one.'
                          : `Tap Start in @${linkCode.botUsername} to link your account`}
                      </p>
                      <span
                        className={`text-xs font-mono px-2 py-0.5 rounded border ${
                          codeExpired
                            ? 'bg-rose-500/15 border-rose-500/40 text-rose-300'
                            : 'bg-sky-500/10 border-sky-500/30 text-sky-200'
                        }`}
                      >
                        {codeExpired ? 'Expired' : `Expires in ${formatCountdown(msRemaining)}`}
                      </span>
                    </div>

                    {!codeExpired && (
                      <>
                        <a
                          href={linkCode.deepLink}
                          target="_blank"
                          rel="noopener noreferrer"
                          className="inline-flex items-center gap-2 rounded-lg bg-emerald-500 hover:bg-emerald-400 px-4 py-2 text-xs font-semibold text-slate-950 transition-colors"
                        >
                          <ExternalLink className="h-3.5 w-3.5" />
                          Open in Telegram
                        </a>

                        <div className="pt-2 border-t border-slate-800 space-y-1.5">
                          <p className="text-[11px] text-slate-400">
                            Or open <strong className="text-slate-200">@{linkCode.botUsername}</strong> manually and send:
                          </p>
                          <div className="flex items-center gap-2">
                            <code className="flex-1 rounded-lg bg-slate-900 border border-slate-700 px-3 py-2 text-xs text-emerald-300 select-all overflow-x-auto">
                              /link {linkCode.code}
                            </code>
                            <button
                              type="button"
                              onClick={() => void handleCopyLinkCommand()}
                              className="inline-flex shrink-0 items-center gap-1.5 rounded-lg border border-slate-700 bg-slate-900 hover:bg-slate-800 px-3 py-2 text-xs font-medium text-slate-200 cursor-pointer"
                            >
                              {copied ? (
                                <>
                                  <Check className="h-3.5 w-3.5 text-emerald-400" />
                                  Copied
                                </>
                              ) : (
                                <>
                                  <Copy className="h-3.5 w-3.5" />
                                  Copy
                                </>
                              )}
                            </button>
                          </div>
                          <p className="text-[11px] text-slate-500">
                            This page checks every few seconds and updates automatically once linked.
                          </p>
                        </div>
                      </>
                    )}
                  </div>
                )}
              </div>
            )}
          </section>

          {/* Account & Preferences Card */}
          <form
            onSubmit={handleSaveProfile}
            className="rounded-2xl bg-slate-900/70 border border-slate-800 p-6 space-y-5"
          >
            <div className="flex items-center gap-2.5">
              <User className="h-5 w-5 text-emerald-400" />
              <h3 className="text-base font-semibold text-white">Account &amp; Digest Preferences</h3>
            </div>

            {profileMsg && (
              <div className="rounded-xl border border-emerald-500/40 bg-emerald-950/30 p-3 flex items-center gap-2 text-xs text-emerald-200">
                <CheckCircle2 className="h-4 w-4 text-emerald-400 shrink-0" />
                <span>{profileMsg}</span>
              </div>
            )}

            {profileError && (
              <div className="rounded-xl border border-rose-500/40 bg-rose-950/40 p-3 flex items-start gap-2 text-xs text-rose-200">
                <AlertTriangle className="h-4 w-4 text-rose-400 shrink-0 mt-0.5" />
                <span>{profileError}</span>
              </div>
            )}

            <div className="grid grid-cols-1 md:grid-cols-2 gap-4">
              <div>
                <label
                  htmlFor="profile-email"
                  className="block text-xs font-medium uppercase tracking-wider text-slate-400 mb-1.5"
                >
                  Account Email
                </label>
                <input
                  id="profile-email"
                  type="text"
                  readOnly
                  value={profile?.email ?? ''}
                  className="w-full rounded-xl bg-slate-950/50 border border-slate-800 px-3.5 py-2.5 text-sm text-slate-400"
                />
              </div>

              <div>
                <label
                  htmlFor="profile-display-name"
                  className="block text-xs font-medium uppercase tracking-wider text-slate-400 mb-1.5"
                >
                  Display Name
                </label>
                <input
                  id="profile-display-name"
                  type="text"
                  maxLength={80}
                  value={displayName}
                  onChange={(e) => {
                    setDisplayName(e.target.value);
                    setProfileMsg(null);
                  }}
                  className="w-full rounded-xl bg-slate-950 border border-slate-700 px-3.5 py-2.5 text-sm text-white focus:outline-none focus:border-emerald-500"
                />
              </div>

              <div>
                <label
                  htmlFor="profile-timezone"
                  className="block text-xs font-medium uppercase tracking-wider text-slate-400 mb-1.5"
                >
                  Timezone
                </label>
                <select
                  id="profile-timezone"
                  value={timezone}
                  onChange={(e) => {
                    setTimezone(e.target.value);
                    setProfileMsg(null);
                  }}
                  className="w-full rounded-xl bg-slate-950 border border-slate-700 px-3.5 py-2.5 text-sm text-white focus:outline-none focus:border-emerald-500"
                >
                  {timezoneOptions.map((tz) => (
                    <option key={tz} value={tz}>
                      {tz}
                    </option>
                  ))}
                </select>
              </div>

              <div className="flex items-end">
                <label className="w-full flex items-center justify-between gap-3 rounded-xl bg-slate-950/70 border border-slate-800 px-4 py-2.5 cursor-pointer">
                  <div>
                    <p className="text-sm font-medium text-slate-100">Weekly Telegram Digest</p>
                    <p className="text-[11px] text-slate-400">
                      Sunday 8:00 PM IST summary in Telegram
                    </p>
                  </div>
                  <input
                    type="checkbox"
                    checked={weeklyDigestEnabled}
                    onChange={(e) => {
                      setWeeklyDigestEnabled(e.target.checked);
                      setProfileMsg(null);
                    }}
                    className="h-4 w-4 accent-emerald-500 cursor-pointer"
                  />
                </label>
              </div>
            </div>

            <div className="flex items-center justify-end pt-2 border-t border-slate-800">
              <button
                type="submit"
                disabled={savingProfile}
                className="inline-flex items-center gap-2 rounded-xl bg-emerald-500 hover:bg-emerald-400 disabled:opacity-40 px-5 py-2.5 text-sm font-semibold text-slate-950 transition-colors cursor-pointer"
              >
                <Save className="h-4 w-4" />
                {savingProfile ? 'Saving…' : 'Save Preferences'}
              </button>
            </div>
          </form>

          {/* Budget Profile Card */}
          {savedMsg && (
            <div className="rounded-xl border border-emerald-500/40 bg-emerald-950/30 p-3.5 flex items-center gap-2.5 text-sm text-emerald-200">
              <CheckCircle2 className="h-4 w-4 text-emerald-400 shrink-0" />
              <span>{savedMsg}</span>
            </div>
          )}

          {budgetError && (
            <div className="rounded-xl border border-rose-500/40 bg-rose-950/40 p-3.5 flex items-start gap-2.5 text-sm text-rose-200">
              <AlertTriangle className="h-4 w-4 text-rose-400 shrink-0 mt-0.5" />
              <span>{budgetError}</span>
            </div>
          )}

          <form
            onSubmit={handleSaveBudget}
            className="rounded-2xl bg-slate-900/70 border border-slate-800 p-6 space-y-6"
          >
            <div>
              <h3 className="text-base font-semibold text-white">Budget Allocation Split</h3>
              <p className="text-xs text-slate-400 mt-0.5">
                Changes apply immediately across Overview gauges, Telegram <code>/budget</code> limits, and weekly digests.
              </p>
            </div>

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
                        setBudgetError(null);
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
                disabled={savingBudget || !isValidSplit}
                className="inline-flex items-center gap-2 rounded-xl bg-emerald-500 hover:bg-emerald-400 disabled:opacity-40 px-5 py-2.5 text-sm font-semibold text-slate-950 transition-colors cursor-pointer"
              >
                <Save className="h-4 w-4" />
                {savingBudget ? 'Saving...' : 'Save Budget Profile'}
              </button>
            </div>
          </form>

          {/* Automation Info Card */}
          <div className="rounded-xl bg-slate-900/50 border border-slate-800 p-5 flex items-start gap-3">
            <Clock className="h-5 w-5 text-sky-400 shrink-0 mt-0.5" />
            <div className="text-xs text-slate-400 space-y-1">
              <p className="text-sm font-semibold text-slate-200">Automated Weekly Schedule</p>
              <p>
                Hangfire runs the recurring <code className="text-emerald-300">weekly-digest</code> job every{' '}
                <strong className="text-slate-200">Sunday at 8:00 PM IST</strong> (cron{' '}
                <code className="text-slate-300">0 20 * * 0</code>), dispatching per-user Gemini coaching summaries directly to opted-in Telegram chats.
              </p>
            </div>
          </div>

          {/* Danger Zone Card */}
          <section className="rounded-2xl bg-rose-950/20 border border-rose-500/30 p-6 space-y-4">
            <div className="flex flex-col sm:flex-row sm:items-center sm:justify-between gap-3">
              <div>
                <h3 className="text-base font-semibold text-rose-200">Reset Account Data</h3>
                <p className="text-xs text-slate-400 mt-0.5">
                  Permanently deletes your expenses, habits, habit logs, weekly reports, budget profile, and disconnects Telegram. Your sign-in account remains active.
                </p>
              </div>
              {!clearConfirmOpen && (
                <button
                  type="button"
                  onClick={() => {
                    setClearConfirmOpen(true);
                    setDangerError(null);
                  }}
                  className="inline-flex shrink-0 items-center gap-2 rounded-xl border border-rose-500/40 bg-rose-500/10 hover:bg-rose-500/20 px-4 py-2 text-xs font-semibold text-rose-200 cursor-pointer"
                >
                  <Trash2 className="h-3.5 w-3.5" />
                  Clear All Data
                </button>
              )}
            </div>

            {dangerError && (
              <div className="rounded-xl border border-rose-500/40 bg-rose-950/40 p-3 flex items-start gap-2 text-xs text-rose-200">
                <AlertTriangle className="h-4 w-4 text-rose-400 shrink-0 mt-0.5" />
                <span>{dangerError}</span>
              </div>
            )}

            {clearConfirmOpen && (
              <div className="rounded-xl bg-slate-950/80 border border-rose-500/40 p-4 space-y-3">
                <p className="text-xs text-rose-200">
                  Type <code className="font-semibold text-white">DELETE</code> to permanently wipe all your LedgerMate data.
                </p>
                <div className="flex flex-col sm:flex-row gap-2">
                  <input
                    type="text"
                    value={clearConfirmText}
                    onChange={(e) => setClearConfirmText(e.target.value)}
                    placeholder="Type DELETE"
                    className="flex-1 rounded-lg bg-slate-900 border border-rose-500/40 px-3 py-2 text-sm text-white focus:outline-none focus:border-rose-400"
                  />
                  <div className="flex gap-2">
                    <button
                      type="button"
                      onClick={() => void handleClearAccountData()}
                      disabled={clearConfirmText.trim().toUpperCase() !== 'DELETE' || clearingData}
                      className="inline-flex items-center gap-1.5 rounded-lg bg-rose-600 hover:bg-rose-500 disabled:opacity-40 px-4 py-2 text-xs font-semibold text-white cursor-pointer"
                    >
                      {clearingData ? (
                        <Loader2 className="h-3.5 w-3.5 animate-spin" />
                      ) : (
                        <Trash2 className="h-3.5 w-3.5" />
                      )}
                      Confirm Wipe
                    </button>
                    <button
                      type="button"
                      onClick={() => {
                        setClearConfirmOpen(false);
                        setClearConfirmText('');
                        setDangerError(null);
                      }}
                      className="rounded-lg border border-slate-700 bg-slate-900 hover:bg-slate-800 px-3.5 py-2 text-xs font-medium text-slate-300 cursor-pointer"
                    >
                      Cancel
                    </button>
                  </div>
                </div>
              </div>
            )}
          </section>
        </>
      )}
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