CREATE TABLE statement_period(
    account_id INTEGER NOT NULL REFERENCES account(id),
    first_date TEXT NOT NULL,
    last_date  TEXT NOT NULL,
    PRIMARY KEY (account_id, first_date, last_date)
);
