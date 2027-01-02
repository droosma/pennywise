CREATE TABLE loan(
    id              INTEGER PRIMARY KEY AUTOINCREMENT,
    account_id      INTEGER NOT NULL REFERENCES account(id),
    from_account_id INTEGER REFERENCES account(id),
    name            TEXT,
    user_id         TEXT NOT NULL,
    lent_at         TEXT NOT NULL,
    asked_on        TEXT,
    stays_cost_on   TEXT
);

CREATE TABLE loan_link(
    loan_id        INTEGER NOT NULL REFERENCES loan(id) ON DELETE CASCADE,
    transaction_id INTEGER NOT NULL REFERENCES bank_transaction(id),
    role           TEXT NOT NULL,
    cents          INTEGER NOT NULL CHECK (typeof(cents) = 'integer' AND cents > 0),
    user_id        TEXT NOT NULL,
    linked_at      TEXT NOT NULL,
    PRIMARY KEY (loan_id, transaction_id, role)
);

CREATE INDEX loan_link_transaction ON loan_link(transaction_id);

CREATE TABLE loan_declined(
    key         TEXT PRIMARY KEY,
    user_id     TEXT NOT NULL,
    declined_at TEXT NOT NULL
);
