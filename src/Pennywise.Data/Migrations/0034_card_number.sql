CREATE TABLE card_number(
    number     TEXT PRIMARY KEY,
    account_id INTEGER NOT NULL REFERENCES account(id)
);
