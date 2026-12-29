CREATE TABLE rule(
    id               INTEGER PRIMARY KEY AUTOINCREMENT,
    counter_account  TEXT,
    creditor_id      TEXT,
    mandate          TEXT,
    text_contains    TEXT,
    money_in         INTEGER,
    other_account_id INTEGER REFERENCES account(id),
    outside_reason   TEXT,
    user_id          TEXT NOT NULL,
    created_at       TEXT NOT NULL,
    CHECK (other_account_id IS NULL OR outside_reason IS NULL)
);

CREATE TABLE rule_line(
    rule_id INTEGER NOT NULL REFERENCES rule(id) ON DELETE CASCADE,
    line_id INTEGER NOT NULL REFERENCES budget_line(id),
    PRIMARY KEY (rule_id, line_id)
);

CREATE TABLE allocation_new(
    id               INTEGER PRIMARY KEY,
    transaction_id   INTEGER NOT NULL REFERENCES bank_transaction(id),
    cents            INTEGER NOT NULL CHECK (typeof(cents) = 'integer'),
    line_id          INTEGER REFERENCES budget_line(id),
    other_account_id INTEGER REFERENCES account(id),
    outside_reason   TEXT,
    placed_by_user   TEXT,
    placed_by_rule   INTEGER,
    CHECK ((line_id IS NOT NULL) + (other_account_id IS NOT NULL) + (outside_reason IS NOT NULL) = 1),
    CHECK ((placed_by_user IS NOT NULL) + (placed_by_rule IS NOT NULL) = 1
        OR (other_account_id IS NOT NULL AND placed_by_user IS NULL AND placed_by_rule IS NULL))
);

INSERT INTO allocation_new SELECT * FROM allocation;
DROP TABLE allocation;
ALTER TABLE allocation_new RENAME TO allocation;
CREATE INDEX allocation_transaction ON allocation(transaction_id);
