CREATE TABLE proposal(
    group_key TEXT PRIMARY KEY,
    kind      TEXT NOT NULL,
    line_ids  TEXT NOT NULL,
    chance    INTEGER NOT NULL CHECK (chance BETWEEN 0 AND 100),
    reason    TEXT NOT NULL,
    model     TEXT NOT NULL,
    asked_at  TEXT NOT NULL,
    budget    INTEGER NOT NULL
);
