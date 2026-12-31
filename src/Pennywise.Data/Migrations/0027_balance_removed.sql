CREATE TABLE balance_removed(
    balance_id INTEGER PRIMARY KEY REFERENCES balance(id),
    user_id    TEXT NOT NULL,
    removed_at TEXT NOT NULL
);
