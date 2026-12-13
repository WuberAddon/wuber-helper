-- Helper 1.1.2 list service: usual hours and long sessions of listed drivers (see src/hours.js).
-- Run once on a database made before this change:
--   npx wrangler d1 execute wuber-helper --remote --file migrations/0001-hours.sql
-- A new database gets these columns from schema.sql and must not run this file.
ALTER TABLE names ADD COLUMN hours INTEGER NOT NULL DEFAULT 0;
ALTER TABLE names ADD COLUMN hours_old INTEGER NOT NULL DEFAULT 0;
ALTER TABLE names ADD COLUMN hours_day INTEGER NOT NULL DEFAULT 0;
ALTER TABLE names ADD COLUMN sess_start INTEGER NOT NULL DEFAULT 0;
ALTER TABLE names ADD COLUMN long_day INTEGER NOT NULL DEFAULT 0;
