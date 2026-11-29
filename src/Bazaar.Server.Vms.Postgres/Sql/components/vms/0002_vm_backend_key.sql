-- Backend key per golden image and per VM (docs/design/16-agent-vms-and-environments.md, "VM backend router"). The router sends each
-- call to the backend named here. Nullable with no default: rows written before this migration have no key, and the lifecycle service
-- fills it on the next write. A null key fails closed in the router. Values match Bazaar.Server.Vms.Lifecycle.VmBackendKeys.

ALTER TABLE golden_image
    ADD COLUMN backend text CHECK (backend IS NULL OR backend IN ('hyperv', 'kvm', 'windows-sandbox'));

ALTER TABLE environment_vm
    ADD COLUMN backend text CHECK (backend IS NULL OR backend IN ('hyperv', 'kvm', 'windows-sandbox'));
