CREATE TABLE joint_stays(
    id    INTEGER PRIMARY KEY,
    date  TEXT NOT NULL,
    cents INTEGER NOT NULL CHECK (typeof(cents) = 'integer' AND cents >= 0)
);
