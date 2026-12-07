-- A shift's tech's secondary regions, by name, ';'-separated. NULL in rows from exports without the column.
ALTER TABLE blocks ADD COLUMN IF NOT EXISTS secondary_regions TEXT;

-- SELECT * views keep the columns they were created with.
CREATE OR REPLACE VIEW current_blocks AS
SELECT * FROM blocks WHERE closed_snapshot_id IS NULL;
