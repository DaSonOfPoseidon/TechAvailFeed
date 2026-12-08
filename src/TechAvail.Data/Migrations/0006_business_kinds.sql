-- Assigned FIELDBUS work arrives as job_business / ticket_business (it only blocks a tech's time).
ALTER TABLE blocks DROP CONSTRAINT IF EXISTS blocks_kind_check;
ALTER TABLE blocks ADD CONSTRAINT blocks_kind_check CHECK (
	kind IN (
		'shift', 'shift_tc', 'job', 'ticket', 'time_off', 'job_moved', 'ticket_moved',
		'job_unassigned', 'ticket_unassigned', 'job_business', 'ticket_business'
	)
);
