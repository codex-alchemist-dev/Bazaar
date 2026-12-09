-- Host-only tap NIC of a KVM VM (docs/design/16-agent-vms-and-environments.md, "Guest interface", amended 2026-12-09).
-- Nullable with no default: rows from before this migration, and every non-KVM VM, have none, and the egress enforcer refuses them.
-- The name is the tap the backend created for the domain: 'bz' plus 12 lowercase hex digits (within the 15-character Linux interface limit).

ALTER TABLE environment_vm
    ADD COLUMN guest_interface text CHECK (guest_interface IS NULL OR guest_interface ~ '^bz[0-9a-f]{12}$');
