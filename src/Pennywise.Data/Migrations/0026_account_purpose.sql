CREATE TABLE account_purpose(
    account_id  INTEGER PRIMARY KEY REFERENCES account(id),
    shops       TEXT NOT NULL CHECK (shops IN ('Unanswered', 'All', 'No')),
    user_id     TEXT NOT NULL,
    answered_at TEXT NOT NULL
);

CREATE TABLE account_line(
    account_id INTEGER NOT NULL REFERENCES account_purpose(account_id),
    line_id    INTEGER NOT NULL REFERENCES budget_line(id),
    PRIMARY KEY (account_id, line_id)
);

CREATE TABLE account_placed(
    transaction_id INTEGER PRIMARY KEY REFERENCES bank_transaction(id)
);
