using System.Data;
using System.Data.Common;
using System.Text.Json.Nodes;
using Bazaar.Server.Security.Audit;

namespace Bazaar.Server.ReadAudit.Npgsql.Tests;

internal sealed class RecordingLog : IAuditLog
{
    public List<AuditEntry> Entries { get; } = [];

    public Func<Task>? OnAppend { get; set; }

    public async Task AppendAsync(AuditEntry e, CancellationToken ct = default)
    {
        Entries.Add(e);
        if (OnAppend is not null)
            await OnAppend().ConfigureAwait(false);
    }

    public IReadOnlyList<JsonObject> Payloads() => Entries.Select(e => JsonNode.Parse(e.Payload)!.AsObject()).ToList();
}

internal sealed class ThrowingLog : IAuditLog
{
    public Task AppendAsync(AuditEntry e, CancellationToken ct = default) => throw new InvalidOperationException("audit store down");
}

internal sealed class FixedClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}

/// <summary>Inner source with canned results. Records the statements that reached it.</summary>
internal sealed class FakeDataSource : DbDataSource
{
    public DataTable Rows { get; set; } = new();

    public object? Scalar { get; set; }

    /// <summary>Wraps the reader the fake command returns, so a test can watch how it is disposed.</summary>
    public Func<DbDataReader, DbDataReader>? WrapReader { get; set; }

    public List<string> Executed { get; } = [];

    public override string ConnectionString => "fake";

    protected override DbConnection CreateDbConnection() => new FakeConnection(this);

    protected override DbCommand CreateDbCommand(string? commandText = null) => new FakeCommand(this) { CommandText = commandText! };

    public static DataTable Table(params (int Id, string Name)[] rows)
    {
        var t = new DataTable();
        t.Columns.Add("id", typeof(int));
        t.Columns.Add("name", typeof(string));
        foreach (var (id, name) in rows)
            t.Rows.Add(id, name);
        return t;
    }
}

internal sealed class FakeConnection(FakeDataSource source) : DbConnection
{
    private ConnectionState _state = ConnectionState.Closed;

    [System.Diagnostics.CodeAnalysis.AllowNull]
    public override string ConnectionString { get; set; } = "fake";

    public override string Database => "fake";

    public override string DataSource => "fake";

    public override string ServerVersion => "0";

    public override ConnectionState State => _state;

    public override void ChangeDatabase(string databaseName) { }

    public override void Close() => _state = ConnectionState.Closed;

    public override void Open() => _state = ConnectionState.Open;

    protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => throw new NotSupportedException();

    protected override DbCommand CreateDbCommand() => new FakeCommand(source) { Connection = this };
}

internal sealed class FakeCommand(FakeDataSource source) : DbCommand
{
    [System.Diagnostics.CodeAnalysis.AllowNull]
    public override string CommandText { get; set; } = string.Empty;

    public override int CommandTimeout { get; set; }

    public override CommandType CommandType { get; set; }

    public override bool DesignTimeVisible { get; set; }

    public override UpdateRowSource UpdatedRowSource { get; set; }

    protected override DbConnection? DbConnection { get; set; }

    protected override DbParameterCollection DbParameterCollection { get; } = new FakeParameters();

    protected override DbTransaction? DbTransaction { get; set; }

    public override void Cancel() { }

    public override int ExecuteNonQuery()
    {
        source.Executed.Add(CommandText);
        return 1;
    }

    public override object? ExecuteScalar()
    {
        source.Executed.Add(CommandText);
        return source.Scalar;
    }

    public override void Prepare() { }

    protected override DbParameter CreateDbParameter() => throw new NotSupportedException();

    protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
    {
        source.Executed.Add(CommandText);
        return source.WrapReader?.Invoke(source.Rows.CreateDataReader()) ?? source.Rows.CreateDataReader();
    }
}

internal sealed class FakeParameters : DbParameterCollection
{
    public override int Count => 0;

    public override object SyncRoot => this;

    public override int Add(object value) => throw new NotSupportedException();

    public override void AddRange(Array values) { }

    public override void Clear() { }

    public override bool Contains(object value) => false;

    public override bool Contains(string value) => false;

    public override void CopyTo(Array array, int index) { }

    public override System.Collections.IEnumerator GetEnumerator() => Array.Empty<object>().GetEnumerator();

    public override int IndexOf(object value) => -1;

    public override int IndexOf(string parameterName) => -1;

    public override void Insert(int index, object value) { }

    public override void Remove(object value) { }

    public override void RemoveAt(int index) { }

    public override void RemoveAt(string parameterName) { }

    protected override DbParameter GetParameter(int index) => throw new NotSupportedException();

    protected override DbParameter GetParameter(string parameterName) => throw new NotSupportedException();

    protected override void SetParameter(int index, DbParameter value) { }

    protected override void SetParameter(string parameterName, DbParameter value) { }
}

/// <summary>Delegates to a real reader and counts how often it is disposed.</summary>
internal sealed class DisposeCountingReader(DbDataReader inner) : DbDataReader
{
    public int Disposals { get; private set; }

    public int Closes { get; private set; }

    public override void Close()
    {
        Closes++;
        inner.Close();
    }

    public override int Depth => inner.Depth;
    public override int FieldCount => inner.FieldCount;
    public override bool HasRows => inner.HasRows;
    public override bool IsClosed => inner.IsClosed;
    public override int RecordsAffected => inner.RecordsAffected;
    public override object this[int ordinal] => inner[ordinal];
    public override object this[string name] => inner[name];
    public override bool GetBoolean(int ordinal) => inner.GetBoolean(ordinal);
    public override byte GetByte(int ordinal) => inner.GetByte(ordinal);
    public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length) => inner.GetBytes(ordinal, dataOffset, buffer, bufferOffset, length);
    public override char GetChar(int ordinal) => inner.GetChar(ordinal);
    public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length) => inner.GetChars(ordinal, dataOffset, buffer, bufferOffset, length);
    public override string GetDataTypeName(int ordinal) => inner.GetDataTypeName(ordinal);
    public override DateTime GetDateTime(int ordinal) => inner.GetDateTime(ordinal);
    public override decimal GetDecimal(int ordinal) => inner.GetDecimal(ordinal);
    public override double GetDouble(int ordinal) => inner.GetDouble(ordinal);
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2093", Justification = "Test fake.")]
    public override Type GetFieldType(int ordinal) => inner.GetFieldType(ordinal);
    public override float GetFloat(int ordinal) => inner.GetFloat(ordinal);
    public override Guid GetGuid(int ordinal) => inner.GetGuid(ordinal);
    public override short GetInt16(int ordinal) => inner.GetInt16(ordinal);
    public override int GetInt32(int ordinal) => inner.GetInt32(ordinal);
    public override long GetInt64(int ordinal) => inner.GetInt64(ordinal);
    public override string GetName(int ordinal) => inner.GetName(ordinal);
    public override int GetOrdinal(string name) => inner.GetOrdinal(name);
    public override string GetString(int ordinal) => inner.GetString(ordinal);
    public override object GetValue(int ordinal) => inner.GetValue(ordinal);
    public override int GetValues(object[] values) => inner.GetValues(values);
    public override bool IsDBNull(int ordinal) => inner.IsDBNull(ordinal);
    public override bool NextResult() => inner.NextResult();
    public override bool Read() => inner.Read();
    public override System.Collections.IEnumerator GetEnumerator() => ((System.Collections.IEnumerable)inner).GetEnumerator();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Disposals++;
        }

        base.Dispose(disposing);
    }
}
