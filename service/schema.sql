CREATE TABLE IF NOT EXISTS names (
  realm TEXT NOT NULL,
  faction TEXT NOT NULL,
  key TEXT NOT NULL,
  name TEXT NOT NULL,
  role TEXT NOT NULL,
  last_open INTEGER NOT NULL DEFAULT 0,
  place INTEGER NOT NULL DEFAULT 0,
  confirmed_day INTEGER NOT NULL,
  added_by TEXT NOT NULL,
  -- usual hours and long sessions (src/hours.js); deleted with the name
  hours INTEGER NOT NULL DEFAULT 0,
  hours_old INTEGER NOT NULL DEFAULT 0,
  hours_day INTEGER NOT NULL DEFAULT 0,
  sess_start INTEGER NOT NULL DEFAULT 0,
  long_day INTEGER NOT NULL DEFAULT 0,
  PRIMARY KEY (realm, faction, key)
);

CREATE INDEX IF NOT EXISTS idx_names_added_by ON names(added_by);
CREATE INDEX IF NOT EXISTS idx_names_confirmed_day ON names(confirmed_day);

CREATE TABLE IF NOT EXISTS removed (
  realm TEXT NOT NULL,
  key TEXT NOT NULL,
  why TEXT NOT NULL,
  at INTEGER NOT NULL,
  by_install TEXT NOT NULL DEFAULT '',
  PRIMARY KEY (realm, key)
);

CREATE TABLE IF NOT EXISTS installs (
  hash TEXT NOT NULL,
  day INTEGER NOT NULL,
  sends INTEGER NOT NULL DEFAULT 0,
  seen INTEGER NOT NULL DEFAULT 0,
  PRIMARY KEY (hash, day)
);

CREATE INDEX IF NOT EXISTS idx_installs_day ON installs(day);

CREATE TABLE IF NOT EXISTS lists (
  realm TEXT NOT NULL,
  faction TEXT NOT NULL,
  body TEXT NOT NULL DEFAULT '',
  made INTEGER NOT NULL DEFAULT 0,
  dirty INTEGER NOT NULL DEFAULT 1,
  ver INTEGER NOT NULL DEFAULT 0,
  PRIMARY KEY (realm, faction)
);

-- Uploads per day and Helper version. No install numbers, addresses or names.
CREATE TABLE IF NOT EXISTS helper_versions (
  day INTEGER NOT NULL,
  version TEXT NOT NULL,
  sends INTEGER NOT NULL DEFAULT 0,
  dropped INTEGER NOT NULL DEFAULT 0,
  PRIMARY KEY (day, version)
);
