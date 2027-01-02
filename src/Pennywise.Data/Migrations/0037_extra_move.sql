CREATE TABLE extra_move(
    id              INTEGER PRIMARY KEY,
    step            INTEGER NOT NULL,
    date            TEXT NOT NULL,
    line_id         INTEGER NOT NULL REFERENCES budget_line(id),
    to_line_id      INTEGER REFERENCES budget_line(id),
    from_account_id INTEGER REFERENCES account(id),
    to_account_id   INTEGER REFERENCES account(id),
    cents           INTEGER NOT NULL CHECK (typeof(cents) = 'integer' AND cents > 0),
    user_id         TEXT NOT NULL,
    made_at         TEXT NOT NULL,
    note            TEXT NOT NULL,
    waits_from      TEXT NOT NULL,
    done            INTEGER NOT NULL DEFAULT 0,
    undone_on       TEXT,
    undone_by       TEXT
);
