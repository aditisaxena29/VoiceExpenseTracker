import { useState } from 'react';
import { Archive, X } from 'lucide-react';
import { api } from '../lib/api';
import type { HabitStatusDto } from '../types/api';

interface Props {
  habit?: HabitStatusDto | null;
  onClose: () => void;
  onSaved: () => void;
}

export function HabitFormModal({ habit, onClose, onSaved }: Props) {
  const isEdit = Boolean(habit);

  const [name, setName] = useState(habit?.name ?? '');
  const [unit, setUnit] = useState(habit?.unit ?? '');
  const [targetValue, setTargetValue] = useState(String(habit?.targetValue ?? 1));
  const [cadence, setCadence] = useState<'daily' | 'weekly'>(
    habit?.cadence?.toLowerCase() === 'weekly' ? 'weekly' : 'daily',
  );
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function handleSubmit(e: React.FormEvent) {
    e.preventDefault();
    const numericTarget = Number(targetValue);
    if (!name.trim()) {
      setError('Enter a habit name.');
      return;
    }
    if (!unit.trim()) {
      setError('Enter a unit (e.g. km, pages, mins, glasses).');
      return;
    }
    if (!Number.isFinite(numericTarget) || numericTarget <= 0) {
      setError('Target must be greater than 0.');
      return;
    }

    setSaving(true);
    setError(null);
    try {
      if (habit) {
        await api.updateHabit(habit.id, {
          name: name.trim(),
          unit: unit.trim(),
          targetValue: numericTarget,
          cadence,
          isActive: true,
        });
      } else {
        await api.createHabit({
          name: name.trim(),
          unit: unit.trim(),
          targetValue: numericTarget,
          cadence,
        });
      }
      onSaved();
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Failed to save habit.');
    } finally {
      setSaving(false);
    }
  }

  async function handleArchive() {
    if (!habit) return;
    setSaving(true);
    setError(null);
    try {
      await api.updateHabit(habit.id, {
        name: habit.name,
        unit: habit.unit,
        targetValue: habit.targetValue > 0 ? habit.targetValue : 1,
        cadence: habit.cadence.toLowerCase() === 'weekly' ? 'weekly' : 'daily',
        isActive: false,
      });
      onSaved();
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Failed to archive habit.');
    } finally {
      setSaving(false);
    }
  }

  return (
    <div className="fixed inset-0 z-50 flex items-center justify-center bg-slate-950/80 backdrop-blur-sm p-4">
      <div className="w-full max-w-md rounded-2xl bg-slate-900 border border-slate-700 shadow-2xl overflow-hidden">
        <div className="flex items-center justify-between px-5 py-4 border-b border-slate-800">
          <h3 className="text-base font-semibold text-white">
            {isEdit ? 'Edit Habit Target' : 'Create New Habit'}
          </h3>
          <button
            type="button"
            onClick={onClose}
            className="text-slate-400 hover:text-white p-1 rounded-lg hover:bg-slate-800 cursor-pointer"
          >
            <X className="h-4 w-4" />
          </button>
        </div>

        <form onSubmit={handleSubmit} className="p-5 space-y-4">
          {error && (
            <div className="rounded-lg bg-rose-950/50 border border-rose-500/40 px-3 py-2 text-xs text-rose-200">
              {error}
            </div>
          )}

          <div>
            <label className="block text-xs font-medium text-slate-400 mb-1.5">Habit Name</label>
            <input
              type="text"
              value={name}
              onChange={(e) => setName(e.target.value)}
              placeholder="e.g. Running, Reading, Meditation"
              required
              className="w-full rounded-lg bg-slate-950 border border-slate-700 px-3 py-2 text-sm text-white focus:outline-none focus:border-emerald-500"
            />
          </div>

          <div className="grid grid-cols-2 gap-3">
            <div>
              <label className="block text-xs font-medium text-slate-400 mb-1.5">Target Value</label>
              <input
                type="number"
                step="0.1"
                min="0.1"
                value={targetValue}
                onChange={(e) => setTargetValue(e.target.value)}
                required
                className="w-full rounded-lg bg-slate-950 border border-slate-700 px-3 py-2 text-sm text-white focus:outline-none focus:border-emerald-500"
              />
            </div>

            <div>
              <label className="block text-xs font-medium text-slate-400 mb-1.5">Unit</label>
              <input
                type="text"
                value={unit}
                onChange={(e) => setUnit(e.target.value)}
                placeholder="km, pages, mins"
                required
                className="w-full rounded-lg bg-slate-950 border border-slate-700 px-3 py-2 text-sm text-white focus:outline-none focus:border-emerald-500"
              />
            </div>
          </div>

          <div>
            <label className="block text-xs font-medium text-slate-400 mb-1.5">Cadence</label>
            <div className="grid grid-cols-2 gap-2">
              {(['daily', 'weekly'] as const).map((opt) => (
                <button
                  key={opt}
                  type="button"
                  onClick={() => setCadence(opt)}
                  className={`py-2 rounded-lg text-sm font-medium capitalize border transition-colors cursor-pointer ${
                    cadence === opt
                      ? 'bg-emerald-500/15 text-emerald-300 border-emerald-500/40'
                      : 'bg-slate-950 text-slate-400 border-slate-700 hover:text-slate-100'
                  }`}
                >
                  {opt}
                </button>
              ))}
            </div>
          </div>

          <div className="flex items-center justify-between gap-2 pt-2">
            {isEdit ? (
              <button
                type="button"
                disabled={saving}
                onClick={() => void handleArchive()}
                className="inline-flex items-center gap-1.5 rounded-lg border border-rose-500/40 px-3 py-2 text-xs font-medium text-rose-300 hover:bg-rose-950/40 cursor-pointer"
              >
                <Archive className="h-3.5 w-3.5" />
                Archive
              </button>
            ) : (
              <span />
            )}

            <div className="flex items-center gap-2">
              <button
                type="button"
                onClick={onClose}
                className="rounded-lg border border-slate-700 px-4 py-2 text-sm font-medium text-slate-300 hover:bg-slate-800 cursor-pointer"
              >
                Cancel
              </button>
              <button
                type="submit"
                disabled={saving}
                className="rounded-lg bg-emerald-500 hover:bg-emerald-400 disabled:opacity-50 px-4 py-2 text-sm font-semibold text-slate-950 cursor-pointer"
              >
                {saving ? 'Saving...' : isEdit ? 'Save' : 'Create Habit'}
              </button>
            </div>
          </div>
        </form>
      </div>
    </div>
  );
}