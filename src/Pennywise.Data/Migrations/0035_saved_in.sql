CREATE TABLE saved_in(
    owner      TEXT PRIMARY KEY,
    account_id INTEGER NOT NULL REFERENCES account(id)
);

CREATE TABLE to_ask(
    line_id INTEGER PRIMARY KEY REFERENCES budget_line(id)
);

INSERT INTO to_ask(line_id)
SELECT id FROM budget_line
WHERE owner <> 'joint' AND through_joint = 0 AND kind IN ('Bill', 'Reserve', 'Saving') AND stopped_from IS NULL;

ALTER TABLE reserve_start RENAME TO reserve_start_positive;

CREATE TABLE reserve_start(
    line_id INTEGER NOT NULL REFERENCES budget_line(id),
    date    TEXT NOT NULL,
    cents   INTEGER NOT NULL CHECK (typeof(cents) = 'integer'),
    PRIMARY KEY (line_id, date)
);

INSERT INTO reserve_start(line_id, date, cents) SELECT line_id, date, cents FROM reserve_start_positive;

DROP TABLE reserve_start_positive;
