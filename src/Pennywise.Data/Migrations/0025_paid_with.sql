CREATE TABLE paid_with(
    transaction_id INTEGER NOT NULL REFERENCES bank_transaction(id),
    transfer_id    INTEGER NOT NULL REFERENCES bank_transaction(id),
    account_id     INTEGER NOT NULL REFERENCES account(id),
    user_id        TEXT NOT NULL,
    answered_at    TEXT NOT NULL,
    transfer_was   TEXT,
    PRIMARY KEY (transaction_id, transfer_id)
);
