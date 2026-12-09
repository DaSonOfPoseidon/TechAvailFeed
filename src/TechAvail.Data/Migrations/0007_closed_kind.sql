-- Company-wide closures arrive as closed rows (time off linked to no tech). The kind check is found by what it
-- checks, as in 0006: a database that renamed its old blocks table to blocks_legacy (0001) has an auto-numbered name.
DO $$
DECLARE
	old_check TEXT;
BEGIN
	FOR old_check IN
		SELECT conname FROM pg_constraint
		WHERE conrelid = 'blocks'::regclass AND contype = 'c' AND pg_get_constraintdef(oid) LIKE '%kind%'
	LOOP
		EXECUTE format('ALTER TABLE blocks DROP CONSTRAINT %I', old_check);
	END LOOP;
END $$;

ALTER TABLE blocks ADD CONSTRAINT blocks_kind_check CHECK (
	kind IN (
		'shift', 'shift_tc', 'job', 'ticket', 'time_off', 'job_moved', 'ticket_moved',
		'job_unassigned', 'ticket_unassigned', 'job_business', 'ticket_business', 'closed'
	)
);
