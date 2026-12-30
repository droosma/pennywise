ALTER TABLE app_user ADD COLUMN person TEXT;

CREATE UNIQUE INDEX app_user_person ON app_user(person);

UPDATE account
SET owner = COALESCE((SELECT NULLIF(name, '') FROM app_user WHERE app_user.id = account.owner), owner)
WHERE owner <> 'joint';
