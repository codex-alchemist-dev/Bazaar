using Bazaar.Server.Security.Audit.Checkpoints;

namespace Bazaar.Server.Security.Audit.Db;

/// <summary>
/// A checkpoint as stored: the checkpoint record, the signing key identifier and the signature over
/// <see cref="AuditCheckpoint.SignedBytes"/>. The store never signs and never holds a key. The type is neutral (the anchor service
/// takes it); the Postgres checkpoint store that persists it lives in <c>Bazaar.Server.Security.Postgres</c>.
/// </summary>
public sealed record StoredAuditCheckpoint(AuditCheckpoint Checkpoint, string KeyId, byte[] Signature);
