-- The turn an interrupt frame suspended (doc 24 section 3, doc 06 "Concurrency and recovery"). resume_turn_id (common 0015) names the
-- turn; resume_request is the opaque run request needed to re-enter it; resumed_at is set once it has been re-entered, so a crash
-- between the frame's pop and the resume leaves a row the sweep finds again.
ALTER TABLE interrupt_frame
    ADD COLUMN resume_request text        NULL,
    ADD COLUMN resumed_at     timestamptz NULL;

CREATE INDEX interrupt_frame_resume_due_idx ON interrupt_frame (pushed_at, id)
    WHERE resume_turn_id IS NOT NULL AND resumed_at IS NULL AND state IN ('done', 'cancelled');
