import { useEffect, useState } from 'react';
import { NavLink, Outlet } from 'react-router-dom';
import {
  BotMessageSquare,
  FileText,
  Flame,
  LayoutDashboard,
  LogOut,
  Receipt,
  SlidersHorizontal,
  Sparkles,
} from 'lucide-react';
import { useAuth } from '../auth/AuthContext';
import { api } from '../lib/api';

const NAV_ITEMS = [
  { to: '/', label: 'Overview', icon: LayoutDashboard, end: true },
  { to: '/expenses', label: 'Expenses', icon: Receipt },
  { to: '/habits', label: 'Habits', icon: Flame },
  { to: '/analytics', label: 'AI Analyst', icon: Sparkles },
  { to: '/reports', label: 'Weekly Reports', icon: FileText },
  { to: '/settings', label: 'Settings', icon: SlidersHorizontal },
];

export function Layout() {
  const { user, signOut } = useAuth();
  const [apiOnline, setApiOnline] = useState<boolean | null>(null);
  const [signingOut, setSigningOut] = useState(false);

  useEffect(() => {
    let active = true;
    api
      .getHealth()
      .then((res) => {
        if (active) setApiOnline(res.status === 'healthy');
      })
      .catch(() => {
        if (active) setApiOnline(false);
      });
    return () => {
      active = false;
    };
  }, []);

  const displayName =
    (user?.user_metadata?.full_name as string | undefined) ||
    (user?.user_metadata?.name as string | undefined) ||
    user?.email?.split('@')[0] ||
    'Account';

  async function handleSignOut() {
    setSigningOut(true);
    try {
      await signOut();
    } finally {
      setSigningOut(false);
    }
  }

  return (
    <div className="min-h-screen flex flex-col md:flex-row bg-slate-950 text-slate-100">
      <aside className="w-full md:w-64 border-b md:border-b-0 md:border-r border-slate-800 bg-slate-900/70 backdrop-blur px-4 py-5 flex flex-col justify-between">
        <div>
          <div className="flex items-center justify-between gap-2 px-2 mb-6">
            <div className="flex items-center gap-2.5 min-w-0">
              <div className="h-9 w-9 shrink-0 rounded-xl bg-emerald-500/15 border border-emerald-500/30 flex items-center justify-center text-emerald-400">
                <BotMessageSquare className="h-5 w-5" />
              </div>
              <div className="min-w-0">
                <h1 className="text-sm font-semibold tracking-tight text-white">LedgerMate</h1>
                <p className="text-xs text-slate-400">Finance &amp; Habits AI</p>
              </div>
            </div>

            <button
              type="button"
              onClick={() => void handleSignOut()}
              disabled={signingOut}
              title="Sign out"
              className="md:hidden inline-flex items-center gap-1.5 rounded-lg border border-slate-700 bg-slate-950/70 px-2.5 py-1.5 text-xs font-medium text-slate-300 hover:bg-slate-800 hover:text-white disabled:opacity-50 cursor-pointer"
            >
              <LogOut className="h-3.5 w-3.5" />
              <span>Sign out</span>
            </button>
          </div>

          <nav className="flex md:flex-col gap-1 overflow-x-auto pb-1 md:pb-0">
            {NAV_ITEMS.map(({ to, label, icon: Icon, end }) => (
              <NavLink
                key={to}
                to={to}
                end={end}
                className={({ isActive }) =>
                  `flex items-center gap-2.5 px-3 py-2 rounded-lg text-sm font-medium whitespace-nowrap transition-colors ${
                    isActive
                      ? 'bg-emerald-500/15 text-emerald-300 border border-emerald-500/30'
                      : 'text-slate-400 hover:text-slate-100 hover:bg-slate-800/70 border border-transparent'
                  }`
                }
              >
                <Icon className="h-4 w-4 shrink-0" />
                <span>{label}</span>
              </NavLink>
            ))}
          </nav>
        </div>

        <div className="hidden md:flex flex-col gap-2.5 mt-6">
          <div className="rounded-lg bg-slate-950/70 border border-slate-800 px-3 py-2.5 space-y-2">
            <div className="min-w-0">
              <p className="text-xs font-medium text-slate-200 truncate">{displayName}</p>
              {user?.email && (
                <p className="text-[11px] text-slate-400 truncate">{user.email}</p>
              )}
            </div>
            <button
              type="button"
              onClick={() => void handleSignOut()}
              disabled={signingOut}
              className="w-full inline-flex items-center justify-center gap-1.5 rounded-md border border-slate-700 bg-slate-900 px-2.5 py-1.5 text-xs font-medium text-slate-300 hover:bg-slate-800 hover:text-white disabled:opacity-50 transition-colors cursor-pointer"
            >
              <LogOut className="h-3.5 w-3.5" />
              <span>{signingOut ? 'Signing out…' : 'Sign out'}</span>
            </button>
          </div>

          <div className="flex items-center gap-2 px-3 py-2.5 rounded-lg bg-slate-950/70 border border-slate-800 text-xs">
            <span
              className={`h-2 w-2 rounded-full ${
                apiOnline === true
                  ? 'bg-emerald-400'
                  : apiOnline === false
                    ? 'bg-rose-400'
                    : 'bg-amber-400 animate-pulse'
              }`}
            />
            <span className="text-slate-300">
              {apiOnline === true
                ? 'API & Supabase Online'
                : apiOnline === false
                  ? 'Backend Unreachable'
                  : 'Checking API...'}
            </span>
          </div>
        </div>
      </aside>

      <main className="flex-1 min-w-0 p-4 sm:p-6 lg:p-8 overflow-y-auto">
        <div className="max-w-7xl mx-auto">
          <Outlet />
        </div>
      </main>
    </div>
  );
}