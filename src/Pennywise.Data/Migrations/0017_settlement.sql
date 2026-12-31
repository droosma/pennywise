CREATE TABLE settlement(
    id               INTEGER PRIMARY KEY AUTOINCREMENT,
    kind             TEXT NOT NULL CHECK (kind IN ('PaidBack', 'FromPot', 'FromBills', 'PassedOn', 'PaidFor')),
    payment_id       INTEGER NOT NULL REFERENCES bank_transaction(id),
    difference_cents INTEGER NOT NULL CHECK (typeof(difference_cents) = 'integer'),
    person           TEXT,
    advance_id       INTEGER REFERENCES settlement(id) ON DELETE CASCADE,
    user_id          TEXT NOT NULL,
    settled_at       TEXT NOT NULL,
    CHECK ((kind = 'PaidFor') <= (person IS NOT NULL AND advance_id IS NULL))
);

CREATE TABLE settlement_member(
    transaction_id INTEGER PRIMARY KEY REFERENCES bank_transaction(id),
    settlement_id  INTEGER NOT NULL REFERENCES settlement(id) ON DELETE CASCADE
);
CREATE INDEX settlement_member_settlement ON settlement_member(settlement_id);

CREATE TABLE allocation_new(
    id               INTEGER PRIMARY KEY,
    transaction_id   INTEGER NOT NULL REFERENCES bank_transaction(id),
    cents            INTEGER NOT NULL CHECK (typeof(cents) = 'integer'),
    line_id          INTEGER REFERENCES budget_line(id),
    other_account_id INTEGER REFERENCES account(id),
    outside_reason   TEXT,
    placed_by_user   TEXT,
    placed_by_rule   INTEGER,
    settlement_id    INTEGER REFERENCES settlement(id),
    CHECK ((line_id IS NOT NULL) + (other_account_id IS NOT NULL) + (outside_reason IS NOT NULL) = 1
        OR (line_id IS NULL AND other_account_id IS NULL AND outside_reason IS NULL AND settlement_id IS NOT NULL)),
    CHECK ((placed_by_user IS NOT NULL) + (placed_by_rule IS NOT NULL) = 1
        OR (other_account_id IS NOT NULL AND placed_by_user IS NULL AND placed_by_rule IS NULL))
);

INSERT INTO allocation_new SELECT *, NULL FROM allocation;
DROP TABLE allocation;
ALTER TABLE allocation_new RENAME TO allocation;
CREATE INDEX allocation_transaction ON allocation(transaction_id);
CREATE INDEX allocation_settlement ON allocation(settlement_id);
