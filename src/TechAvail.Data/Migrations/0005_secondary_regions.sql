-- A shift's tech's secondary regions, by name, ';'-separated. NULL when the export lacks the column or sends it blank.
ALTER TABLE blocks ADD COLUMN IF NOT EXISTS secondary_regions TEXT;

-- SELECT * views keep the columns they were created with.
CREATE OR REPLACE VIEW current_blocks AS
SELECT * FROM blocks WHERE closed_snapshot_id IS NULL;
