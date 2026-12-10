-- Doc 32 section 5, "Resuming a device" (PROPOSED): why a device was revoked. Only a sign-out is resumable by the same passkey; every other
-- revocation (owner or coworker revoke, person suspension, refresh reuse) leaves this null and stays final.
ALTER TABLE device ADD COLUMN revoked_reason text CHECK (revoked_reason IS NULL OR revoked_reason = 'signout');

-- A resumed device starts a new credential chain, so the absolute refresh lifetime counts from the resume, not from the device's first sign-in.
ALTER TABLE device ADD COLUMN chain_started_at timestamptz;
