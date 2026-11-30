namespace Bazaar.Server.Reimport.Tests;

/// <summary>The pure resolver (doc 76 section 6.2, section 14 "Resolver matrix").</summary>
public sealed class ThreeWayResolverTests
{
    private static readonly ThreeWayResolver _resolver = new();

    private static Dictionary<string, string?> Map(params (string Key, string? Value)[] pairs) =>
        pairs.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);

    [Fact]
    public void Theirs_unchanged_ours_stands_even_when_ours_changed()
    {
        var r = _resolver.Resolve(Map(("f", "1")), Map(("f", "9")), Map(("f", "1")));
        Assert.Equal("9", r.Resolved["f"]);
        Assert.Empty(r.AppliedFields);
        Assert.Empty(r.Conflicts);
    }

    [Fact]
    public void Theirs_unchanged_and_ours_unchanged_changes_nothing()
    {
        var r = _resolver.Resolve(Map(("f", "1")), Map(("f", "1")), Map(("f", "1")));
        Assert.Equal("1", r.Resolved["f"]);
        Assert.Empty(r.AppliedFields);
        Assert.Empty(r.Conflicts);
    }

    [Fact]
    public void Theirs_changed_ours_unchanged_applies_theirs()
    {
        var r = _resolver.Resolve(Map(("f", "1")), Map(("f", "1")), Map(("f", "2")));
        Assert.Equal("2", r.Resolved["f"]);
        Assert.Equal(["f"], r.AppliedFields);
        Assert.Empty(r.Conflicts);
    }

    [Fact]
    public void Both_changed_to_the_same_value_is_no_conflict_and_ours_stands()
    {
        var r = _resolver.Resolve(Map(("f", "1")), Map(("f", "2")), Map(("f", "2")));
        Assert.Equal("2", r.Resolved["f"]);
        Assert.Empty(r.AppliedFields);
        Assert.Empty(r.Conflicts);
    }

    [Fact]
    public void Both_changed_to_different_values_is_a_conflict_and_ours_stays_in_place()
    {
        var r = _resolver.Resolve(Map(("f", "1")), Map(("f", "3")), Map(("f", "2")));
        Assert.Equal("3", r.Resolved["f"]);
        Assert.Empty(r.AppliedFields);
        var c = Assert.Single(r.Conflicts);
        Assert.Equal(("f", "1", "3", "2"), (c.Field, c.Base, c.Ours, c.Theirs));
    }

    [Fact]
    public void A_field_theirs_does_not_carry_is_never_a_request_to_clear_it()
    {
        var r = _resolver.Resolve(Map(("a", "1"), ("b", "1")), Map(("a", "1"), ("b", "5")), Map(("a", "2")));
        Assert.Equal(["a"], r.AppliedFields);
        Assert.DoesNotContain("b", r.Resolved.Keys);
        Assert.Empty(r.Conflicts);
    }

    [Fact]
    public void Null_and_empty_are_different_values()
    {
        // Base null, ours null, theirs "" is a change by the source, not a no-op.
        var r = _resolver.Resolve(Map(("f", null)), Map(("f", null)), Map(("f", string.Empty)));
        Assert.Equal(["f"], r.AppliedFields);
        Assert.Equal(string.Empty, r.Resolved["f"]);

        // Theirs explicitly null while the base had a value is a change too (the source carries the field).
        var cleared = _resolver.Resolve(Map(("f", "x")), Map(("f", "x")), Map(("f", null)));
        Assert.Equal(["f"], cleared.AppliedFields);
        Assert.Null(cleared.Resolved["f"]);
    }

    [Fact]
    public void A_field_missing_from_base_and_ours_counts_as_null()
    {
        var r = _resolver.Resolve(Map(), Map(), Map(("f", "new")));
        Assert.Equal(["f"], r.AppliedFields);
    }

    [Fact]
    public void A_mixed_object_resolves_each_field_independently()
    {
        var r = _resolver.Resolve(
            Map(("a", "1"), ("b", "1"), ("c", "1"), ("d", "1")),
            Map(("a", "9"), ("b", "1"), ("c", "2"), ("d", "3")),
            Map(("a", "1"), ("b", "2"), ("c", "2"), ("d", "4")));
        Assert.Equal(["b"], r.AppliedFields);
        Assert.Equal(["d"], r.Conflicts.Select(c => c.Field));
        Assert.Equal("9", r.Resolved["a"]);
        Assert.Equal("2", r.Resolved["b"]);
        Assert.Equal("2", r.Resolved["c"]);
        Assert.Equal("3", r.Resolved["d"]);
    }

    [Fact]
    public void The_resolver_self_test_matrix_holds()
    {
        Assert.True(ReimportHealth.MatrixHolds());
    }

    private sealed class DateProjection : IFieldProjection
    {
        public bool TryProject(string field, string? value, out string? projected, out string? reason)
        {
            reason = null;
            projected = value;
            if (field != "due" || value is null)
            {
                return true;
            }

            if (DateTimeOffset.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var d))
            {
                projected = d.UtcDateTime.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
                return true;
            }

            reason = "not a date";
            return false;
        }
    }

    [Fact]
    public void A_pure_round_trip_with_no_edit_reports_zero_changes_after_projection()
    {
        // The export wrote the date as a short form; the stored object holds a full timestamp.
        var projection = new DateProjection();
        var stored = Map(("due", "2026-12-01T00:00:00Z"));
        var exported = Map(("due", "2026-12-01"));

        var theirs = FieldProjector.Project(projection, "task", "t1", exported).Fields;
        var baseline = FieldProjector.Project(projection, "task", "t1", exported).Fields;
        var ours = FieldProjector.Project(projection, "task", "t1", stored).Fields;
        var r = _resolver.Resolve(baseline, ours, theirs);
        Assert.Empty(r.AppliedFields);
        Assert.Empty(r.Conflicts);

        // Without projection the same round trip would report a user change.
        var raw = _resolver.Resolve(exported, stored, exported);
        Assert.Empty(raw.AppliedFields); // theirs == base, ours stands: only ours-vs-theirs comparisons need the projection
        var rawEdit = _resolver.Resolve(exported, stored, Map(("due", "2026-12-02")));
        Assert.Single(rawEdit.Conflicts);
    }

    [Fact]
    public void An_uncoercible_theirs_value_is_reported_and_never_dropped_silently()
    {
        var p = FieldProjector.Project(new DateProjection(), "task", "t1", Map(("due", "tomorrow-ish"), ("title", "x")));
        var rejected = Assert.Single(p.Rejected);
        Assert.Equal(("task", "t1", "due", "tomorrow-ish", "not a date"), (rejected.TargetKind, rejected.TargetId, rejected.Field, rejected.Value, rejected.Reason));
        Assert.DoesNotContain("due", p.Fields.Keys);
        Assert.Equal("x", p.Fields["title"]);
    }
}
