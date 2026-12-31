CREATE TABLE timeline_hidden(
    user_id    TEXT NOT NULL,
    account_id INTEGER NOT NULL REFERENCES account(id),
    PRIMARY KEY (user_id, account_id)
);
