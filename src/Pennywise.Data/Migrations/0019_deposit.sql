CREATE TABLE person_account(
    number      TEXT PRIMARY KEY NOT NULL,
    person      TEXT NOT NULL,
    user_id     TEXT NOT NULL,
    answered_at TEXT NOT NULL
);

ALTER TABLE rule ADD COLUMN deposit_person TEXT;
ALTER TABLE rule ADD COLUMN lowest_cents INTEGER CHECK ((lowest_cents IS NULL) = (deposit_person IS NULL));
ALTER TABLE rule ADD COLUMN highest_cents INTEGER CHECK ((highest_cents IS NULL) = (deposit_person IS NULL));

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
    deposit_person   TEXT,
    deposit_month    TEXT,
    CHECK ((line_id IS NOT NULL) + (other_account_id IS NOT NULL) + (outside_reason IS NOT NULL)
            + (deposit_person IS NOT NULL) = 1
        OR (line_id IS NULL AND other_account_id IS NULL AND outside_reason IS NULL AND deposit_person IS NULL
            AND settlement_id IS NOT NULL)),
    CHECK ((deposit_person IS NULL) = (deposit_month IS NULL)),
    CHECK ((placed_by_user IS NOT NULL) + (placed_by_rule IS NOT NULL) = 1
        OR (other_account_id IS NOT NULL AND placed_by_user IS NULL AND placed_by_rule IS NULL))
);

INSERT INTO allocation_new(id, transaction_id, cents, line_id, other_account_id, outside_reason, placed_by_user, placed_by_rule, settlement_id)
SELECT id, transaction_id, cents, line_id, other_account_id, outside_reason, placed_by_user, placed_by_rule, settlement_id FROM allocation;
DROP TABLE allocation;
ALTER TABLE allocation_new RENAME TO allocation;
CREATE INDEX allocation_transaction ON allocation(transaction_id);
CREATE INDEX allocation_settlement ON allocation(settlement_id);
