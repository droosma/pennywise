CREATE TABLE amount_change (
    change_id INTEGER PRIMARY KEY REFERENCES budget_change(id),
    version_id INTEGER NOT NULL REFERENCES amount_version(id),
    undone_by INTEGER REFERENCES budget_change(id)
);
