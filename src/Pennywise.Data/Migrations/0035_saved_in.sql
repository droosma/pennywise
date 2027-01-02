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
