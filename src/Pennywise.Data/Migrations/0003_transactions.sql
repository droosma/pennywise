CREATE TABLE account(
    id     INTEGER PRIMARY KEY,
    number TEXT NOT NULL UNIQUE,
    name   TEXT NOT NULL,
    kind   TEXT NOT NULL,
    owner  TEXT NOT NULL
);

CREATE TABLE import_file(
    id          INTEGER PRIMARY KEY,
    name        TEXT NOT NULL,
    user_id     TEXT NOT NULL,
    imported_at TEXT NOT NULL
);

CREATE TABLE bank_transaction(
    id              INTEGER PRIMARY KEY,
    account_id      INTEGER NOT NULL REFERENCES account(id),
    reference       TEXT NOT NULL,
    date            TEXT NOT NULL,
    cents           INTEGER NOT NULL CHECK (typeof(cents) = 'integer'),
    counter_account TEXT NOT NULL,
    counter_name    TEXT NOT NULL,
    method          TEXT NOT NULL,
    description     TEXT NOT NULL,
    mandate         TEXT,
    creditor_id     TEXT,
    import_id       INTEGER NOT NULL REFERENCES import_file(id),
    UNIQUE (account_id, reference)
);

CREATE TABLE allocation(
    id               INTEGER PRIMARY KEY,
    transaction_id   INTEGER NOT NULL REFERENCES bank_transaction(id),
    cents            INTEGER NOT NULL CHECK (typeof(cents) = 'integer'),
    line_id          INTEGER REFERENCES budget_line(id),
    other_account_id INTEGER REFERENCES account(id),
    outside_reason   TEXT,
    placed_by_user   TEXT,
    placed_by_rule   INTEGER,
    CHECK ((line_id IS NOT NULL) + (other_account_id IS NOT NULL) + (outside_reason IS NOT NULL) = 1),
    CHECK ((placed_by_user IS NOT NULL) + (placed_by_rule IS NOT NULL) = 1)
);

CREATE INDEX allocation_transaction ON allocation(transaction_id);

CREATE TRIGGER bank_transaction_no_update BEFORE UPDATE ON bank_transaction
BEGIN SELECT RAISE(ABORT, 'bank_transaction is as imported: no update'); END;

CREATE TRIGGER bank_transaction_no_delete BEFORE DELETE ON bank_transaction
BEGIN SELECT RAISE(ABORT, 'bank_transaction is as imported: no delete'); END;

CREATE TRIGGER bank_transaction_no_replace BEFORE INSERT ON bank_transaction
WHEN EXISTS (SELECT 1 FROM bank_transaction
             WHERE id = NEW.id OR (account_id = NEW.account_id AND reference = NEW.reference))
BEGIN SELECT RAISE(ABORT, 'bank_transaction is as imported: no replace'); END;
