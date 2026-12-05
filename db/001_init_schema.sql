-- ============================================================
-- 001_init_schema.sql
-- Core schema, constraints, RLS policies, and read-only views
-- ============================================================

CREATE EXTENSION IF NOT EXISTS pgcrypto;

-- 1. Users (PII table - never exposed to text_to_sql_reader)
CREATE TABLE IF NOT EXISTS public.users (
    id                UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    email             TEXT UNIQUE NOT NULL,
    display_name      TEXT NOT NULL,
    telegram_chat_id  BIGINT UNIQUE,
    currency          CHAR(3) NOT NULL DEFAULT 'INR',
    timezone          TEXT NOT NULL DEFAULT 'Asia/Kolkata',
    created_at        TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at        TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- 2. Budget Profiles (Deterministic 50/30/20 or custom split)
CREATE TABLE IF NOT EXISTS public.budget_profiles (
    id              UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    user_id         UUID UNIQUE NOT NULL REFERENCES public.users(id) ON DELETE CASCADE,
    monthly_income  NUMERIC(12, 2) NOT NULL CHECK (monthly_income >= 0),
    needs_pct       SMALLINT NOT NULL DEFAULT 50 CHECK (needs_pct BETWEEN 0 AND 100),
    wants_pct       SMALLINT NOT NULL DEFAULT 30 CHECK (wants_pct BETWEEN 0 AND 100),
    invest_pct      SMALLINT NOT NULL DEFAULT 20 CHECK (invest_pct BETWEEN 0 AND 100),
    updated_at      TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CONSTRAINT chk_budget_split_100 CHECK (needs_pct + wants_pct + invest_pct = 100)
);

-- 3. Inbound Messages (Webhook idempotency & multimodal pipeline audit)
CREATE TABLE IF NOT EXISTS public.inbound_messages (
    id                   UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    user_id              UUID NOT NULL REFERENCES public.users(id) ON DELETE CASCADE,
    channel              TEXT NOT NULL CHECK (channel IN ('telegram', 'web_pwa')),
    external_message_id  TEXT NOT NULL,
    message_type         TEXT NOT NULL CHECK (message_type IN ('voice', 'text')),
    transcript           TEXT,
    llm_raw_output       JSONB,
    status               TEXT NOT NULL DEFAULT 'received'
                         CHECK (status IN ('received', 'transcribed', 'extracted', 'completed', 'failed', 'needs_review')),
    error_detail         TEXT,
    created_at           TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    processed_at         TIMESTAMPTZ,
    CONSTRAINT uq_inbound_channel_ext_id UNIQUE (channel, external_message_id)
);

-- 4. Expenses
CREATE TABLE IF NOT EXISTS public.expenses (
    id                 UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    user_id            UUID NOT NULL REFERENCES public.users(id) ON DELETE CASCADE,
    source_message_id  UUID REFERENCES public.inbound_messages(id) ON DELETE SET NULL,
    amount             NUMERIC(12, 2) NOT NULL CHECK (amount > 0),
    currency           CHAR(3) NOT NULL DEFAULT 'INR',
    bucket             TEXT NOT NULL CHECK (bucket IN ('needs', 'wants', 'invest')),
    category           TEXT NOT NULL,
    merchant           TEXT,
    description        TEXT,
    occurred_at        TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    is_verified        BOOLEAN NOT NULL DEFAULT TRUE,
    created_at         TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- 5. Habits
CREATE TABLE IF NOT EXISTS public.habits (
    id            UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    user_id       UUID NOT NULL REFERENCES public.users(id) ON DELETE CASCADE,
    name          TEXT NOT NULL,
    unit          TEXT NOT NULL DEFAULT 'count',
    target_value  NUMERIC(10, 2) NOT NULL DEFAULT 1 CHECK (target_value > 0),
    cadence       TEXT NOT NULL DEFAULT 'daily' CHECK (cadence IN ('daily', 'weekly')),
    is_active     BOOLEAN NOT NULL DEFAULT TRUE,
    created_at    TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CONSTRAINT uq_user_habit_name UNIQUE (user_id, name)
);

-- 6. Habit Logs
CREATE TABLE IF NOT EXISTS public.habit_logs (
    id                 UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    user_id            UUID NOT NULL REFERENCES public.users(id) ON DELETE CASCADE,
    habit_id           UUID NOT NULL REFERENCES public.habits(id) ON DELETE CASCADE,
    source_message_id  UUID REFERENCES public.inbound_messages(id) ON DELETE SET NULL,
    value              NUMERIC(10, 2) NOT NULL DEFAULT 1 CHECK (value > 0),
    logged_date        DATE NOT NULL DEFAULT CURRENT_DATE,
    notes              TEXT,
    created_at         TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- 7. Weekly Reports (Sunday snapshots sent via Telegram / Resend)
CREATE TABLE IF NOT EXISTS public.weekly_reports (
    id                    UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    user_id               UUID NOT NULL REFERENCES public.users(id) ON DELETE CASCADE,
    week_start            DATE NOT NULL,
    week_end              DATE NOT NULL,
    total_spent           NUMERIC(12, 2) NOT NULL DEFAULT 0,
    needs_spent           NUMERIC(12, 2) NOT NULL DEFAULT 0,
    wants_spent           NUMERIC(12, 2) NOT NULL DEFAULT 0,
    invest_spent          NUMERIC(12, 2) NOT NULL DEFAULT 0,
    habit_completion_pct  NUMERIC(5, 2) NOT NULL DEFAULT 0,
    summary_markdown      TEXT,
    delivered_via         TEXT CHECK (delivered_via IN ('telegram', 'email', 'both')),
    sent_at               TIMESTAMPTZ,
    created_at            TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CONSTRAINT uq_user_week_report UNIQUE (user_id, week_start)
);

-- 8. Text-to-SQL Audit Log (Observability & guardrail telemetry)
CREATE TABLE IF NOT EXISTS public.sql_query_audit (
    id                UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    user_id           UUID NOT NULL REFERENCES public.users(id) ON DELETE CASCADE,
    natural_question  TEXT NOT NULL,
    generated_sql     TEXT NOT NULL,
    was_blocked       BOOLEAN NOT NULL DEFAULT FALSE,
    block_reason      TEXT,
    execution_ms      INTEGER,
    row_count         INTEGER,
    created_at        TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- ============================================================
-- Performance Indexes
-- ============================================================
CREATE INDEX IF NOT EXISTS idx_expenses_user_occurred
    ON public.expenses (user_id, occurred_at DESC);

CREATE INDEX IF NOT EXISTS idx_expenses_user_bucket
    ON public.expenses (user_id, bucket);

CREATE INDEX IF NOT EXISTS idx_habit_logs_user_date
    ON public.habit_logs (user_id, logged_date DESC);

CREATE INDEX IF NOT EXISTS idx_inbound_messages_status
    ON public.inbound_messages (status, created_at);

-- ============================================================
-- Row-Level Security (Fail-Closed Tenant Isolation)
-- ============================================================
ALTER TABLE public.users ENABLE ROW LEVEL SECURITY;
ALTER TABLE public.budget_profiles   ENABLE ROW LEVEL SECURITY;
ALTER TABLE public.inbound_messages  ENABLE ROW LEVEL SECURITY;
ALTER TABLE public.expenses          ENABLE ROW LEVEL SECURITY;
ALTER TABLE public.habits            ENABLE ROW LEVEL SECURITY;
ALTER TABLE public.habit_logs        ENABLE ROW LEVEL SECURITY;
ALTER TABLE public.weekly_reports    ENABLE ROW LEVEL SECURITY;
ALTER TABLE public.sql_query_audit   ENABLE ROW LEVEL SECURITY;

DROP POLICY IF EXISTS rls_budget_profiles_select ON public.budget_profiles;
CREATE POLICY rls_budget_profiles_select ON public.budget_profiles
    FOR SELECT USING (user_id = NULLIF(current_setting('app.current_user_id', true), '')::uuid);

DROP POLICY IF EXISTS rls_expenses_select ON public.expenses;
CREATE POLICY rls_expenses_select ON public.expenses
    FOR SELECT USING (user_id = NULLIF(current_setting('app.current_user_id', true), '')::uuid);

DROP POLICY IF EXISTS rls_habits_select ON public.habits;
CREATE POLICY rls_habits_select ON public.habits
    FOR SELECT USING (user_id = NULLIF(current_setting('app.current_user_id', true), '')::uuid);

DROP POLICY IF EXISTS rls_habit_logs_select ON public.habit_logs;
CREATE POLICY rls_habit_logs_select ON public.habit_logs
    FOR SELECT USING (user_id = NULLIF(current_setting('app.current_user_id', true), '')::uuid);

DROP POLICY IF EXISTS rls_weekly_reports_select ON public.weekly_reports;
CREATE POLICY rls_weekly_reports_select ON public.weekly_reports
    FOR SELECT USING (user_id = NULLIF(current_setting('app.current_user_id', true), '')::uuid);

-- ============================================================
-- Read-Only Views for Text-to-SQL (security_invoker = true)
-- ============================================================
CREATE OR REPLACE VIEW public.v_expenses
WITH (security_invoker = true) AS
SELECT
    id,
    amount,
    currency,
    bucket,
    category,
    merchant,
    description,
    occurred_at,
    occurred_at::date AS expense_date
FROM public.expenses;

CREATE OR REPLACE VIEW public.v_habit_logs
WITH (security_invoker = true) AS
SELECT
    hl.id AS log_id,
    h.name AS habit_name,
    h.unit,
    h.target_value,
    h.cadence,
    hl.value,
    hl.logged_date,
    hl.notes
FROM public.habit_logs hl
JOIN public.habits h ON h.id = hl.habit_id;

CREATE OR REPLACE VIEW public.v_budget_status
WITH (security_invoker = true) AS
SELECT
    monthly_income,
    needs_pct,
    wants_pct,
    invest_pct,
    ROUND(monthly_income * needs_pct / 100.0, 2) AS needs_budget,
    ROUND(monthly_income * wants_pct / 100.0, 2) AS wants_budget,
    ROUND(monthly_income * invest_pct / 100.0, 2) AS invest_budget,
    updated_at
FROM public.budget_profiles;

CREATE OR REPLACE VIEW public.v_weekly_reports
WITH (security_invoker = true) AS
SELECT
    week_start,
    week_end,
    total_spent,
    needs_spent,
    wants_spent,
    invest_spent,
    habit_completion_pct,
    summary_markdown
FROM public.weekly_reports;

-- ============================================================
-- Lockdown Permissions for text_to_sql_reader
-- ============================================================
REVOKE ALL ON ALL TABLES IN SCHEMA public FROM text_to_sql_reader;
GRANT USAGE ON SCHEMA public TO text_to_sql_reader;

-- security_invoker views check base-table SELECT privileges as the caller,
-- while RLS filters rows and users/inbound_messages/sql_query_audit stay inaccessible.
GRANT SELECT ON
    public.budget_profiles,
    public.expenses,
    public.habits,
    public.habit_logs,
    public.weekly_reports,
    public.v_expenses,
    public.v_habit_logs,
    public.v_budget_status,
    public.v_weekly_reports
TO text_to_sql_reader;

-- Defense-in-depth: cap runaway LLM queries and enforce read-only sessions
ALTER ROLE text_to_sql_reader SET statement_timeout = '3s';
ALTER ROLE text_to_sql_reader SET default_transaction_read_only = on;