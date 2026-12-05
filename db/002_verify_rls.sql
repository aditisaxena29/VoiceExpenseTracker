-- ============================================================
-- Block 1: Seed 2 dummy users & allow postgres to test via SET ROLE
-- ============================================================
GRANT text_to_sql_reader TO postgres;

INSERT INTO public.users (email, display_name, telegram_chat_id)
VALUES
    ('userA@test.com', 'User A', 1000001),
    ('userB@test.com', 'User B', 1000002)
ON CONFLICT (email) DO NOTHING;

INSERT INTO public.expenses (user_id, amount, bucket, category, merchant, description)
SELECT id, 450.00, 'needs', 'Groceries', 'Blinkit', 'User A groceries'
FROM public.users WHERE email = 'userA@test.com';

INSERT INTO public.expenses (user_id, amount, bucket, category, merchant, description)
SELECT id, 1200.00, 'wants', 'Dining', 'Zomato', 'User B dinner'
FROM public.users WHERE email = 'userB@test.com';

-- Grab User A's UUID for Block 2
SELECT id, email FROM public.users WHERE email IN ('userA@test.com', 'userB@test.com');