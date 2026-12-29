CREATE TABLE balance(
    id         INTEGER PRIMARY KEY,
    account_id INTEGER NOT NULL REFERENCES account(id),
    date       TEXT NOT NULL,
    cents      INTEGER NOT NULL CHECK (typeof(cents) = 'integer'),
    user_id    TEXT NOT NULL,
    entered_at TEXT NOT NULL
);

CREATE TRIGGER balance_no_update BEFORE UPDATE ON balance
BEGIN SELECT RAISE(ABORT, 'balance is history: no update'); END;

CREATE TRIGGER balance_no_delete BEFORE DELETE ON balance
BEGIN SELECT RAISE(ABORT, 'balance is history: no delete'); END;

CREATE TRIGGER balance_no_replace BEFORE INSERT ON balance
WHEN EXISTS (SELECT 1 FROM balance WHERE id = NEW.id)
BEGIN SELECT RAISE(ABORT, 'balance is history: no replace'); END;

CREATE TABLE pot_setting(
    id               INTEGER PRIMARY KEY CHECK (id = 1),
    buffer_cents     INTEGER NOT NULL CHECK (typeof(buffer_cents) = 'integer' AND buffer_cents >= 0),
    bills_account_id INTEGER REFERENCES account(id),
    revision         INTEGER NOT NULL
);

CREATE TABLE reserve_start(
    line_id INTEGER PRIMARY KEY REFERENCES budget_line(id),
    date    TEXT NOT NULL,
    cents   INTEGER NOT NULL CHECK (typeof(cents) = 'integer' AND cents >= 0)
);

CREATE TABLE due_month(
    line_id INTEGER PRIMARY KEY REFERENCES budget_line(id),
    month   INTEGER NOT NULL CHECK (month BETWEEN 1 AND 12)
);
