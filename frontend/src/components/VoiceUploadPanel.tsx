import { useEffect, useRef, useState } from 'react';
import { AlertTriangle, CheckCircle2, Mic, Square, Upload } from 'lucide-react';
import { api } from '../lib/api';
import type { VoiceUploadResponse } from '../types/api';

interface Props {
  onIngested: () => void;
}

export function VoiceUploadPanel({ onIngested }: Props) {
  const [recording, setRecording] = useState(false);
  const [seconds, setSeconds] = useState(0);
  const [audioBlob, setAudioBlob] = useState<Blob | File | null>(null);
  const [audioUrl, setAudioUrl] = useState<string | null>(null);
  const [fileName, setFileName] = useState<string>('voice-note.webm');
  const [uploading, setUploading] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [result, setResult] = useState<VoiceUploadResponse | null>(null);

  const recorderRef = useRef<MediaRecorder | null>(null);
  const chunksRef = useRef<BlobPart[]>([]);
  const fileInputRef = useRef<HTMLInputElement | null>(null);

  useEffect(() => {
    if (!recording) return;
    const id = window.setInterval(() => setSeconds((s) => s + 1), 1000);
    return () => window.clearInterval(id);
  }, [recording]);

  useEffect(() => {
    return () => {
      if (audioUrl) URL.revokeObjectURL(audioUrl);
    };
  }, [audioUrl]);

  function setPreview(blob: Blob | File, name: string) {
    if (audioUrl) URL.revokeObjectURL(audioUrl);
    setAudioBlob(blob);
    setFileName(name);
    setAudioUrl(URL.createObjectURL(blob));
    setError(null);
    setResult(null);
  }

  async function startRecording() {
    setError(null);
    setResult(null);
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
        setPreview(blob, `browser-recording.${ext}`);
      };

      recorderRef.current = recorder;
      setSeconds(0);
      setRecording(true);
      recorder.start();
    } catch (err) {
      setError(
        err instanceof Error
          ? `Microphone unavailable: ${err.message}`
          : 'Could not access microphone.',
      );
    }
  }

  function stopRecording() {
    recorderRef.current?.stop();
    setRecording(false);
  }

  function handleFileChange(e: React.ChangeEvent<HTMLInputElement>) {
    const file = e.target.files?.[0];
    if (!file) return;
    setPreview(file, file.name);
  }

  async function handleUpload() {
    if (!audioBlob) return;
    setUploading(true);
    setError(null);
    setResult(null);
    try {
      const res = await api.uploadVoiceNote(audioBlob, fileName);
      setResult(res);
      onIngested();
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Voice ingestion failed.');
    } finally {
      setUploading(false);
    }
  }

  const transcript = result?.transcript ?? result?.rawTranscript ?? result?.text;

  return (
    <div className="rounded-xl bg-slate-900/80 border border-emerald-500/30 p-5 space-y-4">
      <div className="flex flex-col sm:flex-row sm:items-center sm:justify-between gap-3">
        <div>
          <h3 className="text-sm font-semibold text-white">Voice Expense &amp; Habit Logger</h3>
          <p className="text-xs text-slate-400 mt-0.5">
            Record directly in your browser or upload an audio clip (.ogg, .mp3, .wav, .m4a, .webm) to run Groq STT + Gemini extraction.
          </p>
        </div>

        <div className="flex flex-wrap items-center gap-2">
          {!recording ? (
            <button
              type="button"
              onClick={() => void startRecording()}
              className="inline-flex items-center gap-2 rounded-lg bg-emerald-500 hover:bg-emerald-400 px-3.5 py-2 text-xs font-semibold text-slate-950 transition-colors cursor-pointer"
            >
              <Mic className="h-3.5 w-3.5" />
              Record Voice
            </button>
          ) : (
            <button
              type="button"
              onClick={stopRecording}
              className="inline-flex items-center gap-2 rounded-lg bg-rose-500 hover:bg-rose-400 px-3.5 py-2 text-xs font-semibold text-white animate-pulse cursor-pointer"
            >
              <Square className="h-3.5 w-3.5" />
              Stop ({seconds}s)
            </button>
          )}

          <input
            ref={fileInputRef}
            type="file"
            accept="audio/*,.ogg,.mp3,.wav,.m4a,.webm"
            onChange={handleFileChange}
            className="hidden"
          />
          <button
            type="button"
            onClick={() => fileInputRef.current?.click()}
            className="inline-flex items-center gap-2 rounded-lg bg-slate-800 hover:bg-slate-700 border border-slate-700 px-3.5 py-2 text-xs font-medium text-slate-100 cursor-pointer"
          >
            <Upload className="h-3.5 w-3.5" />
            Choose Audio File
          </button>
        </div>
      </div>

      {audioUrl && (
        <div className="flex flex-col sm:flex-row sm:items-center gap-3 rounded-lg bg-slate-950/80 border border-slate-800 p-3">
          <div className="flex-1 min-w-0">
            <p className="text-xs text-slate-300 font-medium truncate mb-1.5">{fileName}</p>
            <audio controls src={audioUrl} className="w-full h-8" />
          </div>
          <button
            type="button"
            disabled={uploading}
            onClick={() => void handleUpload()}
            className="shrink-0 rounded-lg bg-sky-500 hover:bg-sky-400 disabled:opacity-50 px-4 py-2 text-xs font-semibold text-slate-950 cursor-pointer"
          >
            {uploading ? 'Processing with AI...' : 'Transcribe & Save'}
          </button>
        </div>
      )}

      {error && (
        <div className="rounded-lg bg-rose-950/40 border border-rose-500/40 p-3 flex items-start gap-2 text-xs text-rose-200">
          <AlertTriangle className="h-4 w-4 text-rose-400 shrink-0 mt-0.5" />
          <span>{error}</span>
        </div>
      )}

      {result && (
        <div className="rounded-lg bg-emerald-950/30 border border-emerald-500/40 p-3 text-xs text-emerald-100 space-y-1.5">
          <div className="flex items-center gap-1.5 font-semibold text-emerald-300">
            <CheckCircle2 className="h-4 w-4" />
            Voice log processed and synced to ledger
          </div>
          {transcript && (
            <p className="text-slate-200">
              <span className="text-slate-400">Transcript:</span> “{transcript}”
            </p>
          )}
          {result.reply && <p className="text-slate-300 whitespace-pre-line">{result.reply}</p>}
          {!transcript && !result.reply && (
            <pre className="text-[11px] text-slate-300 overflow-x-auto bg-slate-950/60 p-2 rounded">
              {JSON.stringify(result, null, 2)}
            </pre>
          )}
        </div>
      )}
    </div>
  );
}