CREATE TABLE bill_parts(
    id             INTEGER PRIMARY KEY AUTOINCREMENT,
    party_key      TEXT NOT NULL,
    from_date      TEXT,
    transaction_id INTEGER REFERENCES bank_transaction(id),
    user_id        TEXT NOT NULL,
    said_at        TEXT NOT NULL,
    CHECK ((from_date IS NULL) <> (transaction_id IS NULL))
);

CREATE TABLE bill_part(
    bill_id INTEGER NOT NULL REFERENCES bill_parts(id),
    line_id INTEGER NOT NULL REFERENCES budget_line(id),
    cents   INTEGER NOT NULL CHECK (typeof(cents) = 'integer' AND cents <> 0),
    PRIMARY KEY (bill_id, line_id)
);

CREATE TRIGGER bill_parts_no_update BEFORE UPDATE ON bill_parts
BEGIN SELECT RAISE(ABORT, 'bill_parts is history: no update'); END;

CREATE TRIGGER bill_parts_no_delete BEFORE DELETE ON bill_parts
BEGIN SELECT RAISE(ABORT, 'bill_parts is history: no delete'); END;

CREATE TRIGGER bill_part_no_update BEFORE UPDATE ON bill_part
BEGIN SELECT RAISE(ABORT, 'bill_part is history: no update'); END;

CREATE TRIGGER bill_part_no_delete BEFORE DELETE ON bill_part
BEGIN SELECT RAISE(ABORT, 'bill_part is history: no delete'); END;

ALTER TABLE rule ADD COLUMN bill_party TEXT;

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
    open_reason      TEXT CHECK (open_reason = 'unknown'),
    CHECK ((line_id IS NOT NULL) + (other_account_id IS NOT NULL) + (outside_reason IS NOT NULL)
            + (deposit_person IS NOT NULL) + (open_reason IS NOT NULL) = 1
        OR (line_id IS NULL AND other_account_id IS NULL AND outside_reason IS NULL AND deposit_person IS NULL
            AND open_reason IS NULL AND settlement_id IS NOT NULL)),
    CHECK ((deposit_person IS NULL) = (deposit_month IS NULL)),
    CHECK ((placed_by_user IS NOT NULL) + (placed_by_rule IS NOT NULL) = 1
        OR (other_account_id IS NOT NULL AND placed_by_user IS NULL AND placed_by_rule IS NULL))
);

INSERT INTO allocation_new(id, transaction_id, cents, line_id, other_account_id, outside_reason, placed_by_user, placed_by_rule,
    settlement_id, deposit_person, deposit_month)
SELECT id, transaction_id, cents, line_id, other_account_id, outside_reason, placed_by_user, placed_by_rule,
    settlement_id, deposit_person, deposit_month FROM allocation;
DROP TABLE allocation;
ALTER TABLE allocation_new RENAME TO allocation;
CREATE INDEX allocation_transaction ON allocation(transaction_id);
CREATE INDEX allocation_settlement ON allocation(settlement_id);
