CREATE TABLE budget_line(
    id           INTEGER PRIMARY KEY,
    owner        TEXT NOT NULL,
    group_name   TEXT NOT NULL,
    name         TEXT NOT NULL,
    part         TEXT,
    kind         TEXT NOT NULL,
    stopped_from TEXT
);

CREATE TABLE amount_version(
    id        INTEGER PRIMARY KEY,
    line_id   INTEGER NOT NULL REFERENCES budget_line(id),
    cents     INTEGER NOT NULL CHECK (typeof(cents) = 'integer'),
    months    INTEGER NOT NULL,
    weeks     INTEGER NOT NULL,
    from_date TEXT,
    CHECK ((months > 0 AND weeks = 0) OR (months = 0 AND weeks > 0))
);

CREATE TABLE income(
    id        INTEGER PRIMARY KEY,
    owner     TEXT NOT NULL,
    cents     INTEGER NOT NULL CHECK (typeof(cents) = 'integer'),
    from_date TEXT
);

CREATE TABLE budget_change(
    id        INTEGER PRIMARY KEY,
    at        TEXT NOT NULL,
    user_id   TEXT NOT NULL,
    kind      TEXT NOT NULL,
    line_id   INTEGER REFERENCES budget_line(id),
    old_value TEXT,
    new_value TEXT,
    note      TEXT
);

CREATE TRIGGER amount_version_no_update BEFORE UPDATE ON amount_version
BEGIN SELECT RAISE(ABORT, 'amount_version is history: no update'); END;

CREATE TRIGGER amount_version_no_delete BEFORE DELETE ON amount_version
BEGIN SELECT RAISE(ABORT, 'amount_version is history: no delete'); END;

CREATE TRIGGER amount_version_no_replace BEFORE INSERT ON amount_version
WHEN EXISTS (SELECT 1 FROM amount_version WHERE id = NEW.id)
BEGIN SELECT RAISE(ABORT, 'amount_version is history: no replace'); END;

CREATE TRIGGER budget_change_no_update BEFORE UPDATE ON budget_change
BEGIN SELECT RAISE(ABORT, 'budget_change is history: no update'); END;

CREATE TRIGGER budget_change_no_delete BEFORE DELETE ON budget_change
BEGIN SELECT RAISE(ABORT, 'budget_change is history: no delete'); END;

CREATE TRIGGER budget_change_no_replace BEFORE INSERT ON budget_change
WHEN EXISTS (SELECT 1 FROM budget_change WHERE id = NEW.id)
BEGIN SELECT RAISE(ABORT, 'budget_change is history: no replace'); END;
