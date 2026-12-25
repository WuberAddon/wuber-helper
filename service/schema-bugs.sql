-- The bug report inbox: a database of its own (binding BUGS), so that it can never fill up the one with the lists.
-- One row per report sent from https://wuber.io/bug/. body is the report, gzipped. Deleted after 60 days.
CREATE TABLE IF NOT EXISTS bug_reports (
  id TEXT NOT NULL PRIMARY KEY,
  at INTEGER NOT NULL,
  version TEXT NOT NULL DEFAULT '',
  verdict TEXT NOT NULL DEFAULT '',
  note TEXT NOT NULL DEFAULT '',
  body BLOB NOT NULL
);

CREATE INDEX IF NOT EXISTS idx_bug_reports_at ON bug_reports(at);

-- Counts for the limits. key 'all': every report of that day and the bytes stored. Any other key: a scrambled address
-- that is different every day, deleted after the day ends and never stored with a report.
CREATE TABLE IF NOT EXISTS bug_counts (
  key TEXT NOT NULL,
  day INTEGER NOT NULL,
  n INTEGER NOT NULL DEFAULT 0,
  bytes INTEGER NOT NULL DEFAULT 0,
  PRIMARY KEY (key, day)
);

CREATE INDEX IF NOT EXISTS idx_bug_counts_day ON bug_counts(day);
