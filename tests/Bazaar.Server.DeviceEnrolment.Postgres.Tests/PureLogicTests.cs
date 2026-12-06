using System.Text.Json;
using System.Text.RegularExpressions;

namespace Bazaar.Server.DeviceEnrolment.Postgres.Tests;

/// <summary>SQL-independent logic: runs without a database.</summary>
public sealed partial class PureLogicTests
{
    [Fact]
    public void Every_device_class_has_a_distinct_lowercase_column_value_that_the_device_check_allows()
    {
        var allowed = new[] { "windows", "linux", "android", "terminal", "other" };
        var names = Enum.GetValues<DeviceClass>().Select(DeviceClassNames.Name).ToList();

        Assert.Equal(Enum.GetValues<DeviceClass>().Length, names.Distinct().Count());
        Assert.All(names, n => Assert.Contains(n, allowed));
    }

    [Fact]
    public void An_unknown_device_class_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => DeviceClassNames.Name((DeviceClass)99));
    }

    [Fact]
    public void The_audit_payload_is_json_with_sorted_keys_and_ids_only()
    {
        var enrolment = Guid.NewGuid();
        var device = Guid.NewGuid();

        var payload = EnrolmentAuditRow.Payload(enrolment, device);

        using var doc = JsonDocument.Parse(payload);
        Assert.Equal(["device_id", "enrolment_id"], doc.RootElement.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(device.ToString("D"), doc.RootElement.GetProperty("device_id").GetString());
        Assert.Equal(enrolment.ToString("D"), doc.RootElement.GetProperty("enrolment_id").GetString());
        Assert.DoesNotMatch(KeyMaterial(), payload.Replace(device.ToString("D"), "").Replace(enrolment.ToString("D"), ""));
    }

    [Fact]
    public void The_audit_kind_is_the_enrolment_kind()
    {
        Assert.Equal("approval_key.enrolled", EnrolmentAuditRow.Kind);
    }

    [GeneratedRegex("(?i)public|private|spki|secret|token")]
    private static partial Regex KeyMaterial();
}
