ALTER TABLE reserve_start RENAME TO reserve_start_single;

CREATE TABLE reserve_start(
    line_id INTEGER NOT NULL REFERENCES budget_line(id),
    date    TEXT NOT NULL,
    cents   INTEGER NOT NULL CHECK (typeof(cents) = 'integer' AND cents >= 0),
    PRIMARY KEY (line_id, date)
);

INSERT INTO reserve_start(line_id, date, cents) SELECT line_id, date, cents FROM reserve_start_single;

DROP TABLE reserve_start_single;
