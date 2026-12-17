import { useEffect, useRef, useState } from 'react';
import {
  AlertTriangle,
  Check,
  ChevronDown,
  ChevronUp,
  Code2,
  Copy,
  Database,
  Download,
  Loader2,
  Mic,
  Send,
  ShieldCheck,
  Sparkles,
  Square,
  Trash2,
} from 'lucide-react';
import { api } from '../lib/api';
import { formatINR } from '../lib/format';
import type { AnalyticsQueryResult } from '../types/api';

interface ChatTurn {
  id: string;
  role: 'user' | 'assistant';
  text: string;
  viaVoice?: boolean;
  result?: AnalyticsQueryResult;
  error?: string;
  timestamp: string;
}

const STARTER_PROMPTS = [
  'How much did I spend by bucket this month?',
  'Show my top 5 spending categories and transaction counts',
  'How much have I spent on Swiggy and Zomato so far?',
  'List all my habits and total logged values this week',
  'What were my 5 largest expenses this month?',
];

const CURRENCY_COL_PATTERN = /(amount|total|spent|spend|budget|income|remaining|cost|price|sum)/i;

function makeId(): string {
  return typeof crypto !== 'undefined' && 'randomUUID' in crypto
    ? crypto.randomUUID()
    : `${Date.now()}-${Math.random().toString(16).slice(2)}`;
}

function formatCell(col: string, val: unknown): string {
  if (val === null || val === undefined) return '—';
  if (typeof val === 'number') {
    if (CURRENCY_COL_PATTERN.test(col) && !/pct|percent|count|days/i.test(col)) {
      return formatINR(val, Number.isInteger(val) ? 0 : 2);
    }
    return Number.isInteger(val) ? val.toLocaleString('en-IN') : val.toFixed(2);
  }
  if (typeof val === 'boolean') return val ? 'Yes' : 'No';
  if (typeof val === 'object') return JSON.stringify(val);
  return String(val);
}

function exportRowsToCsv(columns: string[], rows: Record<string, unknown>[]) {
  const escape = (v: unknown) => {
    const str = v === null || v === undefined ? '' : String(v);
    return /[",\n]/.test(str) ? `"${str.replace(/"/g, '""')}"` : str;
  };
  const lines = [
    columns.map(escape).join(','),
    ...rows.map((r) => columns.map((c) => escape(r[c])).join(',')),
  ];
  const blob = new Blob([lines.join('\n')], { type: 'text/csv;charset=utf-8;' });
  const url = URL.createObjectURL(blob);
  const a = document.createElement('a');
  a.href = url;
  a.download = `voicetracker-query-${new Date().toISOString().slice(0, 10)}.csv`;
  a.click();
  URL.revokeObjectURL(url);
}

export function AnalyticsPage() {
  const [turns, setTurns] = useState<ChatTurn[]>([]);
  const [input, setInput] = useState('');
  const [loading, setLoading] = useState(false);

  const [recording, setRecording] = useState(false);
  const [recordSeconds, setRecordSeconds] = useState(0);
  const [micError, setMicError] = useState<string | null>(null);

  const recorderRef = useRef<MediaRecorder | null>(null);
  const chunksRef = useRef<BlobPart[]>([]);
  const bottomRef = useRef<HTMLDivElement | null>(null);

  useEffect(() => {
    bottomRef.current?.scrollIntoView({ behavior: 'smooth' });
  }, [turns, loading]);

  useEffect(() => {
    if (!recording) return;
    const id = window.setInterval(() => setRecordSeconds((s) => s + 1), 1000);
    return () => window.clearInterval(id);
  }, [recording]);

  async function submitTextQuery(questionText: string) {
    const trimmed = questionText.trim();
    if (!trimmed || loading) return;

    setMicError(null);
    setInput('');

    const userTurn: ChatTurn = {
      id: makeId(),
      role: 'user',
      text: trimmed,
      timestamp: new Date().toLocaleTimeString('en-IN', { hour: '2-digit', minute: '2-digit' }),
    };

    setTurns((prev) => [...prev, userTurn]);
    setLoading(true);

    try {
      const result = await api.queryAnalytics(trimmed);
      setTurns((prev) => [
        ...prev,
        {
          id: makeId(),
          role: 'assistant',
          text: result.answer,
          result,
          timestamp: new Date().toLocaleTimeString('en-IN', { hour: '2-digit', minute: '2-digit' }),
        },
      ]);
    } catch (err) {
      setTurns((prev) => [
        ...prev,
        {
          id: makeId(),
          role: 'assistant',
          text: '',
          error: err instanceof Error ? err.message : 'Analytics query failed.',
          timestamp: new Date().toLocaleTimeString('en-IN', { hour: '2-digit', minute: '2-digit' }),
        },
      ]);
    } finally {
      setLoading(false);
    }
  }

  async function submitVoiceQuery(blob: Blob, filename: string) {
    const userTurnId = makeId();
    setTurns((prev) => [
      ...prev,
      {
        id: userTurnId,
        role: 'user',
        text: 'Voice question (transcribing...)',
        viaVoice: true,
        timestamp: new Date().toLocaleTimeString('en-IN', { hour: '2-digit', minute: '2-digit' }),
      },
    ]);
    setLoading(true);

    try {
      const result = await api.queryAnalyticsAudio(blob, filename);
      const spokenText = result.transcript || result.question || 'Voice question';

      setTurns((prev) => [
        ...prev.map((t) => (t.id === userTurnId ? { ...t, text: spokenText } : t)),
        {
          id: makeId(),
          role: 'assistant',
          text: result.answer,
          result,
          timestamp: new Date().toLocaleTimeString('en-IN', { hour: '2-digit', minute: '2-digit' }),
        },
      ]);
    } catch (err) {
      setTurns((prev) => [
        ...prev.map((t) => (t.id === userTurnId ? { ...t, text: 'Voice question' } : t)),
        {
          id: makeId(),
          role: 'assistant',
          text: '',
          error: err instanceof Error ? err.message : 'Voice analytics query failed.',
          timestamp: new Date().toLocaleTimeString('en-IN', { hour: '2-digit', minute: '2-digit' }),
        },
      ]);
    } finally {
      setLoading(false);
    }
  }

  async function toggleVoiceRecording() {
    if (recording) {
      recorderRef.current?.stop();
      setRecording(false);
      return;
    }

    setMicError(null);
    try {
      const stream = await navigator.mediaDevices.getUserMedia({ audio: true });
      const mimeType = MediaRecorder.isTypeSupported('audio/webm;codecs=opus')
        ? 'audio/webm;codecs=opus'
        : MediaRecorder.isTypeSupported('audio/ogg;codecs=opus')
          ? 'audio/ogg;codecs=opus'
          : '';
      const recorder = mimeType ? new MediaRecorder(stream, { mimeType }) : new MediaRecorder(stream);
      chunksRef.current = [];

      recorder.ondataavailable = (e) => {
        if (e.data.size > 0) chunksRef.current.push(e.data);
      };

      recorder.onstop = () => {
        stream.getTracks().forEach((t) => t.stop());
        const type = recorder.mimeType || 'audio/webm';
        const ext = type.includes('ogg') ? 'ogg' : 'webm';
        const blob = new Blob(chunksRef.current, { type });
        void submitVoiceQuery(blob, `analytics-query.${ext}`);
      };

      recorderRef.current = recorder;
      setRecordSeconds(0);
      setRecording(true);
      recorder.start();
    } catch (err) {
      setMicError(
        err instanceof Error ? `Microphone unavailable: ${err.message}` : 'Could not access microphone.',
      );
    }
  }

  function handleFormSubmit(e: React.FormEvent) {
    e.preventDefault();
    void submitTextQuery(input);
  }

  return (
    <div className="flex flex-col h-[calc(100vh-5rem)] max-h-[920px] space-y-4">
      {/* Header */}
      <div className="flex flex-col sm:flex-row sm:items-center sm:justify-between gap-3 shrink-0">
        <div>
          <h2 className="text-2xl font-bold tracking-tight text-white flex items-center gap-2">
            <Sparkles className="h-5 w-5 text-emerald-400" />
            AI Text-to-SQL Analyst
          </h2>
          <p className="text-sm text-slate-400 mt-0.5">
            Ask questions about your expenses, budgets, or habits by text or voice—executed against read-only RLS views.
          </p>
        </div>

        <div className="flex items-center gap-2">
          <span className="inline-flex items-center gap-1.5 rounded-full bg-emerald-500/10 border border-emerald-500/30 px-3 py-1 text-xs font-medium text-emerald-300">
            <ShieldCheck className="h-3.5 w-3.5" />
            Read-Only RLS Guard
          </span>

          {turns.length > 0 && (
            <button
              type="button"
              onClick={() => setTurns([])}
              className="inline-flex items-center gap-1.5 rounded-lg bg-slate-800 hover:bg-slate-700 border border-slate-700 px-3 py-1.5 text-xs font-medium text-slate-300 cursor-pointer"
            >
              <Trash2 className="h-3.5 w-3.5" />
              Clear
            </button>
          )}
        </div>
      </div>

      {/* Chat Transcript Window */}
      <div className="flex-1 min-h-0 overflow-y-auto rounded-2xl bg-slate-900/50 border border-slate-800 p-4 sm:p-6 space-y-5">
        {turns.length === 0 ? (
          <div className="h-full flex flex-col items-center justify-center text-center max-w-2xl mx-auto py-8">
            <div className="h-12 w-12 rounded-2xl bg-emerald-500/15 border border-emerald-500/30 flex items-center justify-center text-emerald-400 mb-4">
              <Database className="h-6 w-6" />
            </div>
            <h3 className="text-lg font-semibold text-white">Query your personal finance &amp; habit data</h3>
            <p className="text-sm text-slate-400 mt-1">
              Gemini translates your question into validated PostgreSQL, runs it as <code className="text-emerald-300">text_to_sql_reader</code>, and summarizes the exact rows.
            </p>

            <div className="mt-6 flex flex-wrap justify-center gap-2">
              {STARTER_PROMPTS.map((prompt) => (
                <button
                  key={prompt}
                  type="button"
                  onClick={() => void submitTextQuery(prompt)}
                  className="rounded-xl bg-slate-900 hover:bg-slate-800 border border-slate-700 hover:border-emerald-500/40 px-3.5 py-2 text-xs text-slate-200 transition-colors text-left cursor-pointer"
                >
                  {prompt}
                </button>
              ))}
            </div>
          </div>
        ) : (
          <>
            {turns.map((turn) =>
              turn.role === 'user' ? (
                <div key={turn.id} className="flex justify-end">
                  <div className="max-w-xl rounded-2xl rounded-br-sm bg-emerald-500/15 border border-emerald-500/30 px-4 py-3 text-sm text-emerald-50">
                    <div className="flex items-center gap-1.5">
                      {turn.viaVoice && <Mic className="h-3.5 w-3.5 text-emerald-400 shrink-0" />}
                      <span>{turn.text}</span>
                    </div>
                    <p className="text-[10px] text-emerald-300/60 mt-1 text-right">{turn.timestamp}</p>
                  </div>
                </div>
              ) : (
                <AssistantTurnCard key={turn.id} turn={turn} />
              ),
            )}

            {loading && (
              <div className="flex items-center gap-2.5 text-xs text-slate-400 px-2">
                <Loader2 className="h-4 w-4 animate-spin text-emerald-400" />
                <span>Generating SQL, validating read-only bounds, and querying Supabase...</span>
              </div>
            )}
            <div ref={bottomRef} />
          </>
        )}
      </div>

      {/* Mic Error Banner */}
      {micError && (
        <div className="rounded-lg bg-rose-950/40 border border-rose-500/40 px-3.5 py-2 text-xs text-rose-200 flex items-center gap-2 shrink-0">
          <AlertTriangle className="h-4 w-4 text-rose-400 shrink-0" />
          <span>{micError}</span>
        </div>
      )}

      {/* Composer */}
      <form
        onSubmit={handleFormSubmit}
        className="shrink-0 flex items-center gap-2 rounded-2xl bg-slate-900 border border-slate-700 focus-within:border-emerald-500 p-2"
      >
        <button
          type="button"
          disabled={loading}
          onClick={() => void toggleVoiceRecording()}
          title={recording ? 'Stop recording and ask' : 'Ask by voice'}
          className={`inline-flex items-center gap-1.5 rounded-xl px-3 py-2.5 text-xs font-semibold transition-colors cursor-pointer shrink-0 ${
            recording
              ? 'bg-rose-500 hover:bg-rose-400 text-white animate-pulse'
              : 'bg-slate-800 hover:bg-slate-700 text-slate-200'
          }`}
        >
          {recording ? (
            <>
              <Square className="h-3.5 w-3.5" />
              {recordSeconds}s
            </>
          ) : (
            <Mic className="h-4 w-4" />
          )}
        </button>

        <input
          type="text"
          value={input}
          onChange={(e) => setInput(e.target.value)}
          disabled={loading || recording}
          placeholder="Ask anything — e.g. 'How much did I spend on groceries vs dining this month?'"
          className="flex-1 bg-transparent px-2 py-2 text-sm text-white placeholder:text-slate-500 focus:outline-none disabled:opacity-50"
        />

        <button
          type="submit"
          disabled={loading || recording || !input.trim()}
          className="inline-flex items-center gap-1.5 rounded-xl bg-emerald-500 hover:bg-emerald-400 disabled:opacity-40 px-4 py-2.5 text-xs font-semibold text-slate-950 transition-colors cursor-pointer shrink-0"
        >
          <Send className="h-3.5 w-3.5" />
          Ask
        </button>
      </form>
    </div>
  );
}

function AssistantTurnCard({ turn }: { turn: ChatTurn }) {
  const [showSql, setShowSql] = useState(false);
  const [copied, setCopied] = useState(false);

  if (turn.error) {
    return (
      <div className="max-w-3xl rounded-2xl rounded-bl-sm bg-rose-950/40 border border-rose-500/40 p-4 text-sm text-rose-200 flex items-start gap-2.5">
        <AlertTriangle className="h-4 w-4 text-rose-400 shrink-0 mt-0.5" />
        <div>
          <p className="font-semibold text-rose-100">Query blocked or failed</p>
          <p className="text-xs text-rose-300 mt-1">{turn.error}</p>
        </div>
      </div>
    );
  }

  const res = turn.result;

  async function handleCopySql() {
    if (!res?.sql) return;
    await navigator.clipboard.writeText(res.sql);
    setCopied(true);
    window.setTimeout(() => setCopied(false), 1800);
  }

  return (
    <div className="max-w-4xl rounded-2xl rounded-bl-sm bg-slate-900 border border-slate-800 p-4 sm:p-5 space-y-4">
      {/* Natural Language Answer */}
      <div className="text-sm text-slate-100 whitespace-pre-line leading-relaxed">{turn.text}</div>

      {/* Metadata & Action Bar */}
      {res && (
        <div className="flex flex-wrap items-center justify-between gap-2 pt-2 border-t border-slate-800/80 text-xs">
          <div className="flex flex-wrap items-center gap-2 text-slate-400">
            <span className="inline-flex items-center gap-1 rounded-md bg-slate-950 border border-slate-800 px-2 py-1">
              <Database className="h-3 w-3 text-sky-400" />
              {res.rowCount} {res.rowCount === 1 ? 'row' : 'rows'}
            </span>
            {res.executionMs !== undefined && (
              <span className="rounded-md bg-slate-950 border border-slate-800 px-2 py-1">
                {res.executionMs} ms
              </span>
            )}
          </div>

          <div className="flex items-center gap-2">
            {res.sql && (
              <button
                type="button"
                onClick={() => setShowSql((v) => !v)}
                className="inline-flex items-center gap-1 rounded-lg bg-slate-800 hover:bg-slate-700 border border-slate-700 px-2.5 py-1 text-slate-200 cursor-pointer"
              >
                <Code2 className="h-3.5 w-3.5 text-emerald-400" />
                {showSql ? 'Hide SQL' : 'View SQL'}
                {showSql ? <ChevronUp className="h-3 w-3" /> : <ChevronDown className="h-3 w-3" />}
              </button>
            )}

            {res.rows.length > 0 && res.columns.length > 0 && (
              <button
                type="button"
                onClick={() => exportRowsToCsv(res.columns, res.rows)}
                className="inline-flex items-center gap-1 rounded-lg bg-slate-800 hover:bg-slate-700 border border-slate-700 px-2.5 py-1 text-slate-200 cursor-pointer"
              >
                <Download className="h-3.5 w-3.5 text-sky-400" />
                CSV
              </button>
            )}
          </div>
        </div>
      )}

      {/* Collapsible SQL Preview */}
      {res?.sql && showSql && (
        <div className="rounded-xl bg-slate-950 border border-slate-800 overflow-hidden">
          <div className="flex items-center justify-between px-3 py-1.5 border-b border-slate-800 text-[11px] text-slate-400">
            <span className="font-mono">PostgreSQL (read-only)</span>
            <button
              type="button"
              onClick={() => void handleCopySql()}
              className="inline-flex items-center gap-1 text-slate-300 hover:text-white cursor-pointer"
            >
              {copied ? <Check className="h-3 w-3 text-emerald-400" /> : <Copy className="h-3 w-3" />}
              {copied ? 'Copied' : 'Copy'}
            </button>
          </div>
          <pre className="p-3 text-xs font-mono text-emerald-300 overflow-x-auto whitespace-pre-wrap">
            {res.sql}
          </pre>
        </div>
      )}

      {/* Dynamic Data Table */}
      {res && res.rows.length > 0 && res.columns.length > 0 && (
        <div className="rounded-xl border border-slate-800 overflow-hidden">
          <div className="overflow-x-auto max-h-72">
            <table className="w-full text-left border-collapse text-xs">
              <thead className="sticky top-0 bg-slate-950 text-slate-400 uppercase tracking-wider border-b border-slate-800">
                <tr>
                  {res.columns.map((col) => (
                    <th key={col} className="py-2.5 px-3 font-medium whitespace-nowrap">
                      {col.replace(/_/g, ' ')}
                    </th>
                  ))}
                </tr>
              </thead>
              <tbody className="divide-y divide-slate-800/70 bg-slate-950/40">
                {res.rows.map((row, idx) => (
                  <tr key={idx} className="hover:bg-slate-800/40">
                    {res.columns.map((col) => (
                      <td key={col} className="py-2 px-3 text-slate-200 whitespace-nowrap">
                        {formatCell(col, row[col])}
                      </td>
                    ))}
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </div>
      )}

      <p className="text-[10px] text-slate-500">{turn.timestamp}</p>
    </div>
  );
}