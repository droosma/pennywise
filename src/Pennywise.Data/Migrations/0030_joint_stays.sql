CREATE TABLE joint_stays(
    id    INTEGER PRIMARY KEY CHECK (id = 1),
    cents INTEGER NOT NULL CHECK (typeof(cents) = 'integer' AND cents >= 0)
);
