CREATE TABLE amount_together (
    line_id INTEGER NOT NULL REFERENCES budget_line(id),
    other_id INTEGER NOT NULL REFERENCES budget_line(id),
    ticked INTEGER NOT NULL,
    PRIMARY KEY (line_id, other_id)
);
