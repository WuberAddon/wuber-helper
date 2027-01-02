-- One row is used: the download count.
CREATE TABLE IF NOT EXISTS lists (
  realm TEXT NOT NULL,
  faction TEXT NOT NULL,
  body TEXT NOT NULL DEFAULT '',
  made INTEGER NOT NULL DEFAULT 0,
  dirty INTEGER NOT NULL DEFAULT 1,
  ver INTEGER NOT NULL DEFAULT 0,
  PRIMARY KEY (realm, faction)
);
