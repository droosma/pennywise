CREATE TABLE not_own_account(
    number      TEXT PRIMARY KEY NOT NULL,
    user_id     TEXT NOT NULL,
    answered_at TEXT NOT NULL
);
