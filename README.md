flowchart LR
    TG[Telegram Voice / Text] -->|POST /api/telegram/webhook| API[ASP.NET 10 API · Render Docker]
    UI[React + TypeScript · Vercel] -->|REST + CORS| API
    API -->|Whisper Transcription| GROQ[Groq API]
    API -->|Extraction, Text-to-SQL & Digest| GEM[Gemini Flash]
    API -->|Dapper / Npgsql IPv4 Pooler| DB[(Supabase PostgreSQL)]
    API -->|Text-to-SQL Read-Only Role| DB
    HF[Hangfire · 0 20 * * 0 IST] --> DB
    HF -->|Weekly Digest Email| RES[Resend API]
    API -->|OTLP Telemetry| GRAF[Grafana Cloud]
