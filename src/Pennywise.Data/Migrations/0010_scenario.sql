CREATE TABLE scenario(
    id            INTEGER PRIMARY KEY AUTOINCREMENT,
    name          TEXT NOT NULL UNIQUE COLLATE NOCASE,
    start         TEXT NOT NULL,
    savings_cents INTEGER NOT NULL CHECK (typeof(savings_cents) = 'integer'),
    keep_cents    INTEGER NOT NULL CHECK (typeof(keep_cents) = 'integer'),
    user_id       TEXT NOT NULL,
    saved_at      TEXT NOT NULL
);

CREATE TABLE scenario_income(
    id          INTEGER PRIMARY KEY,
    scenario_id INTEGER NOT NULL REFERENCES scenario(id) ON DELETE CASCADE,
    owner       TEXT NOT NULL,
    name        TEXT NOT NULL,
    cents       INTEGER NOT NULL CHECK (typeof(cents) = 'integer'),
    from_date   TEXT NOT NULL,
    up_to       TEXT
);

CREATE TABLE scenario_one_off(
    id          INTEGER PRIMARY KEY,
    scenario_id INTEGER NOT NULL REFERENCES scenario(id) ON DELETE CASCADE,
    name        TEXT NOT NULL,
    cents       INTEGER NOT NULL CHECK (typeof(cents) = 'integer'),
    month       TEXT NOT NULL
);

CREATE TABLE scenario_cut(
    scenario_id INTEGER NOT NULL REFERENCES scenario(id) ON DELETE CASCADE,
    line_id     INTEGER NOT NULL REFERENCES budget_line(id),
    kind        TEXT NOT NULL,
    cents       INTEGER CHECK (cents IS NULL OR typeof(cents) = 'integer'),
    from_date   TEXT NOT NULL,
    PRIMARY KEY (scenario_id, line_id),
    CHECK (kind <> 'Cheaper' OR cents IS NOT NULL)
);
