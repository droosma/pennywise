CREATE TABLE household_event (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    name TEXT NOT NULL,
    line_id INTEGER NOT NULL REFERENCES budget_line(id),
    keep_left_over INTEGER NOT NULL,
    user_id TEXT NOT NULL,
    changed_at TEXT NOT NULL
);

CREATE TABLE event_member (
    transaction_id INTEGER PRIMARY KEY REFERENCES bank_transaction(id) ON DELETE CASCADE,
    event_id INTEGER NOT NULL REFERENCES household_event(id) ON DELETE CASCADE
);
