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
  PRIMARY KEY (realm, faction, key)
);

CREATE INDEX IF NOT EXISTS idx_names_added_by ON names(added_by);
CREATE INDEX IF NOT EXISTS idx_names_confirmed_day ON names(confirmed_day);
CREATE INDEX IF NOT EXISTS idx_names_added_world ON names(added_by, realm, faction);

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

CREATE INDEX IF NOT EXISTS idx_lists_dirty ON lists(realm, faction) WHERE dirty = 1;

-- Uploads per day and Helper version. No install numbers, addresses or names.
CREATE TABLE IF NOT EXISTS helper_versions (
  day INTEGER NOT NULL,
  version TEXT NOT NULL,
  sends INTEGER NOT NULL DEFAULT 0,
  dropped INTEGER NOT NULL DEFAULT 0,
  PRIMARY KEY (day, version)
);

-- Which Wuber channel names worked, one row per install and world. Names of channels only. Deleted after 7 days.
CREATE TABLE IF NOT EXISTS channel_reports (
  realm TEXT NOT NULL,
  faction TEXT NOT NULL,
  hash TEXT NOT NULL,
  at INTEGER NOT NULL,
  live TEXT NOT NULL DEFAULT '',
  dead TEXT NOT NULL DEFAULT '',
  PRIMARY KEY (realm, faction, hash)
);

CREATE INDEX IF NOT EXISTS idx_channel_reports_hash ON channel_reports(hash);
CREATE INDEX IF NOT EXISTS idx_channel_reports_at ON channel_reports(at);
CREATE INDEX IF NOT EXISTS idx_channel_reports_world_at ON channel_reports(realm, faction, at);

-- Which realm type an install says a numeric server id is, one row per server id and install. Deleted after 60 days.
CREATE TABLE IF NOT EXISTS server_claims (
  server_id INTEGER NOT NULL,
  install_hash TEXT NOT NULL,
  realm TEXT NOT NULL,
  at INTEGER NOT NULL,
  PRIMARY KEY (server_id, install_hash)
);

CREATE INDEX IF NOT EXISTS idx_server_claims_at ON server_claims(at);
CREATE INDEX IF NOT EXISTS idx_server_claims_install ON server_claims(install_hash);
