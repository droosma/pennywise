CREATE TABLE calculation(
    version_id INTEGER PRIMARY KEY REFERENCES amount_version(id),
    type       TEXT NOT NULL,
    version    INTEGER NOT NULL,
    data       TEXT NOT NULL
);

CREATE TRIGGER calculation_no_update BEFORE UPDATE ON calculation
BEGIN SELECT RAISE(ABORT, 'calculation is history: no update'); END;

CREATE TRIGGER calculation_no_delete BEFORE DELETE ON calculation
BEGIN SELECT RAISE(ABORT, 'calculation is history: no delete'); END;

CREATE TRIGGER calculation_no_replace BEFORE INSERT ON calculation
WHEN EXISTS (SELECT 1 FROM calculation WHERE version_id = NEW.version_id)
BEGIN SELECT RAISE(ABORT, 'calculation is history: no replace'); END;
