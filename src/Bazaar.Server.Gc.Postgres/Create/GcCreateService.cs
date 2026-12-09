using System.Security.Cryptography;
using System.Text;
using Bazaar.Server.Gc.Create;
using Npgsql;

namespace Bazaar.Server.Gc.Postgres;

/// <summary>A GC to create: its id, title, creator and members. The id is chosen by the caller so a retry finds the same row.</summary>
/// <param name="GcId">The GC id. Use <see cref="GcCreateService.DeterministicGcId"/> for a retry-safe id.</param>
/// <param name="Title">The display title. Trimmed, and at most <see cref="GcCreateService.MaxTitleLength"/> characters.</param>
/// <param name="CreatedBy">The creator's id, stored on the GC.</param>
/// <param name="Members">The members to add. Distinct, and at most the service's member cap.</param>
/// <param name="TypeKey">The GC type key. Defaults to <see cref="GcCreateService.TypeKey"/> (general).</param>
/// <param name="Metadata">String metadata stored on the GC, or null for none.</param>

/// <summary>Raised when a create request breaks a rule. The message names the rule, never the title.</summary>

/// <summary>
/// Creates a general GC with its members (doc 01, minimal create; doc 38 WP-R7 needs it for <c>new_gc</c> pings). The write is
/// idempotent on the GC id: a second call with the same id changes nothing, so a retried fire lands on the same GC. The member
/// cap bounds the fan-out of one create. Lines go through the GC log, not here.
/// </summary>
public sealed class GcCreateService : Bazaar.Server.Gc.Write.IGcProvisioner, IGcEnsurer
{
    /// <summary>The longest title stored, in characters.</summary>
    public const int MaxTitleLength = GcCreationRules.MaxTitleLength;

    /// <summary>The default member cap: the ping fan-out cap (8) plus the creator.</summary>
    public const int DefaultMaxMembers = 9;

    /// <summary>The GC type every trigger-created GC uses (doc 01 seed, <c>general</c>).</summary>
    public const string TypeKey = GcCreationRules.TypeKey;

    /// <summary>The GC type a provisioned project GC uses (seeded in the core schema).</summary>
    public const string ProjectTypeKey = GcCreationRules.ProjectTypeKey;

    /// <summary>The GC type a direct message uses (seeded in the core schema).</summary>
    public const string DmTypeKey = GcCreationRules.DmTypeKey;

    private readonly NpgsqlDataSource _dataSource;
    private readonly int _maxMembers;

    public GcCreateService(NpgsqlDataSource dataSource, int maxMembers = DefaultMaxMembers)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        if (maxMembers < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxMembers), maxMembers, "The member cap must be at least 1.");
        }

        _dataSource = dataSource;
        _maxMembers = maxMembers;
    }

    /// <summary>The member cap this service enforces.</summary>
    public int MaxMembers => _maxMembers;

    /// <summary>
    /// A GC id derived from a seed (for example a trigger and its fire instant), so the same seed always names the same GC.
    /// The bytes are a SHA-256 prefix, not a random id, which is the point.
    /// </summary>
    public static Guid DeterministicGcId(string seed) => GcCreationRules.DeterministicGcId(seed);

    /// <summary>
    /// Creates the GC and its members if the id is new; otherwise does nothing. Returns true when the GC was created by this call.
    /// Throws <see cref="GcCreateRefusedException"/> for a rule break (blank title, duplicate or too many members, no members).
    /// </summary>
    public async Task<bool> EnsureAsync(GcCreateRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var title = Validate(request);

        await using var conn = await _dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

        const string insertGc = """
            INSERT INTO gc (gc_id, type_key, title, created_by, metadata)
            VALUES (@gc_id, @type_key, @title, @created_by, @metadata)
            ON CONFLICT (gc_id) DO NOTHING
            """;
        await using (var cmd = new NpgsqlCommand(insertGc, conn, tx))
        {
            cmd.Parameters.AddWithValue("gc_id", request.GcId);
            cmd.Parameters.AddWithValue("type_key", request.TypeKey);
            cmd.Parameters.AddWithValue("title", title);
            cmd.Parameters.AddWithValue("created_by", request.CreatedBy);
            cmd.Parameters.Add(new NpgsqlParameter("metadata", NpgsqlTypes.NpgsqlDbType.Jsonb)
            {
                Value = System.Text.Json.JsonSerializer.Serialize(request.Metadata ?? new Dictionary<string, string>()),
            });
            var created = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
            if (!created)
            {
                // The GC already exists from an earlier attempt; its members were written with it.
                await tx.RollbackAsync(ct).ConfigureAwait(false);
                return false;
            }
        }

        // Members are written only when this call created the GC, so a plain insert is right. gc_member's key is
        // (gc_id, principal_id, joined_seq) and the table is append-only, so an ON CONFLICT on a narrower key would not match.
        const string insertMember = """
            INSERT INTO gc_member (gc_id, principal_id, role, joined_seq)
            VALUES (@gc_id, @principal_id, 'member', 0)
            """;
        foreach (var member in request.Members)
        {
            await using var cmd = new NpgsqlCommand(insertMember, conn, tx);
            cmd.Parameters.AddWithValue("gc_id", request.GcId);
            cmd.Parameters.AddWithValue("principal_id", member);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
        return true;
    }

    /// <inheritdoc />
    public Task<bool> CreateProjectGcAsync(Guid gcId, string title, Bazaar.Contracts.Gc.GcPrincipal owner, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(owner);
        return EnsureAsync(new GcCreateRequest(gcId, title, owner.Id, [owner.Id], ProjectTypeKey), ct);
    }

    /// <inheritdoc />
    public async Task<bool> CreateAsync(
        Guid gcId,
        string typeKey,
        string title,
        Bazaar.Contracts.Gc.GcPrincipal owner,
        IReadOnlyDictionary<string, string>? metadata,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(typeKey);
        try
        {
            return await EnsureAsync(new GcCreateRequest(gcId, title, owner.Id, [owner.Id], typeKey, metadata), ct).ConfigureAwait(false);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.ForeignKeyViolation)
        {
            throw new GcCreateRefusedException("The GC type is not known.");
        }
    }

    /// <inheritdoc />
    public async Task<Guid?> FindAsync(string typeKey, Guid ownerId, string metadataKey, string metadataValue, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(typeKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(metadataKey);
        ArgumentNullException.ThrowIfNull(metadataValue);

        const string sql = """
            SELECT gc_id FROM gc
            WHERE type_key = @type_key AND created_by = @owner AND metadata ->> @key = @value
            ORDER BY created_at, gc_id
            LIMIT 1
            """;
        await using var cmd = _dataSource.CreateCommand(sql);
        cmd.Parameters.AddWithValue("type_key", typeKey);
        cmd.Parameters.AddWithValue("owner", ownerId);
        cmd.Parameters.AddWithValue("key", metadataKey);
        cmd.Parameters.AddWithValue("value", metadataValue);
        var result = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return result is Guid id ? id : null;
    }

    /// <inheritdoc />
    public async Task<bool> AddMemberAsync(Guid gcId, Bazaar.Contracts.Gc.GcPrincipal member, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(member);
        await using var conn = await _dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

        // The GC row lock serialises this with appends and with a concurrent add of the same member.
        long head;
        await using (var lockCmd = new NpgsqlCommand("SELECT head_seq FROM gc WHERE gc_id = @gc_id FOR UPDATE", conn, tx))
        {
            lockCmd.Parameters.AddWithValue("gc_id", gcId);
            var value = await lockCmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
            if (value is not long headSeq)
            {
                throw new GcCreateRefusedException("The GC does not exist.");
            }

            head = headSeq;
        }

        await using (var current = new NpgsqlCommand(
            "SELECT 1 FROM gc_member_current WHERE gc_id = @gc_id AND principal_id = @p AND left_seq IS NULL", conn, tx))
        {
            current.Parameters.AddWithValue("gc_id", gcId);
            current.Parameters.AddWithValue("p", member.Id);
            if (await current.ExecuteScalarAsync(ct).ConfigureAwait(false) is not null)
            {
                await tx.RollbackAsync(ct).ConfigureAwait(false);
                return false;
            }
        }

        await using (var insert = new NpgsqlCommand(
            "INSERT INTO gc_member (gc_id, principal_id, role, joined_seq) VALUES (@gc_id, @p, 'member', @seq)", conn, tx))
        {
            insert.Parameters.AddWithValue("gc_id", gcId);
            insert.Parameters.AddWithValue("p", member.Id);
            insert.Parameters.AddWithValue("seq", head);
            await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
        return true;
    }

    /// <inheritdoc />
    public async Task<Guid> EnsureDmAsync(Bazaar.Contracts.Gc.GcPrincipal first, Bazaar.Contracts.Gc.GcPrincipal second, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        if (first.Id == Guid.Empty || second.Id == Guid.Empty)
        {
            throw new GcCreateRefusedException("A DM needs two principals with ids.");
        }

        if (first.Id == second.Id)
        {
            throw new GcCreateRefusedException("A DM needs two different principals.");
        }

        var (low, high) = first.Id.CompareTo(second.Id) < 0 ? (first, second) : (second, first);
        var gcId = DeterministicGcId($"dm:{low.Id:D}:{high.Id:D}");
        var title = $"{low.DisplayName} and {high.DisplayName}".Trim();
        if (string.IsNullOrWhiteSpace(title))
        {
            title = "Direct message";
        }

        await EnsureAsync(new GcCreateRequest(gcId, title, low.Id, [low.Id, high.Id], DmTypeKey), ct).ConfigureAwait(false);
        return gcId;
    }

    /// <summary>
    /// Cuts a title to <see cref="MaxTitleLength"/> characters without splitting a UTF-16
    /// surrogate pair, so the stored title never ends in a lone high surrogate.
    /// </summary>
    public static string TruncateTitle(string title)
    {
        if (title.Length <= MaxTitleLength)
        {
            return title;
        }

        var cut = MaxTitleLength;
        if (char.IsHighSurrogate(title[cut - 1]))
        {
            cut--;
        }

        return title[..cut];
    }

    private string Validate(GcCreateRequest request)
    {
        if (request.GcId == Guid.Empty)
        {
            throw new GcCreateRefusedException("The GC id is empty.");
        }

        var title = request.Title?.Trim();
        if (string.IsNullOrEmpty(title))
        {
            throw new GcCreateRefusedException("The GC title is blank.");
        }

        // NUL cannot be stored in a Postgres text column, so it is a refused request here and not a failed insert.
        if (title.Contains('\0'))
        {
            throw new GcCreateRefusedException("The GC title holds a NUL character.");
        }

        title = TruncateTitle(title);

        if (request.Members.Count == 0)
        {
            throw new GcCreateRefusedException("A GC needs at least one member.");
        }

        if (request.Members.Distinct().Count() != request.Members.Count)
        {
            throw new GcCreateRefusedException("A GC member is listed twice.");
        }

        if (request.Members.Count > _maxMembers)
        {
            throw new GcCreateRefusedException($"A GC takes at most {_maxMembers} members.");
        }

        return title;
    }
}
