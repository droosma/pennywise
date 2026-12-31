CREATE TABLE meter(
    id   INTEGER PRIMARY KEY,
    name TEXT NOT NULL UNIQUE COLLATE NOCASE,
    unit TEXT NOT NULL
);

CREATE TABLE reading(
    id         INTEGER PRIMARY KEY,
    meter_id   INTEGER NOT NULL REFERENCES meter(id),
    date       TEXT NOT NULL,
    value      TEXT NOT NULL,
    new_meter  INTEGER NOT NULL,
    user_id    TEXT NOT NULL,
    entered_at TEXT NOT NULL
);

CREATE TABLE meter_link(
    line_id  INTEGER NOT NULL REFERENCES budget_line(id),
    block    TEXT NOT NULL,
    row_name TEXT NOT NULL,
    meter_id INTEGER NOT NULL REFERENCES meter(id),
    minus_id INTEGER REFERENCES meter(id),
    PRIMARY KEY (line_id, block, row_name)
);

CREATE TABLE reading_removed(
    reading_id INTEGER PRIMARY KEY REFERENCES reading(id),
    user_id    TEXT NOT NULL,
    removed_at TEXT NOT NULL
);
