using System.Globalization;
using System.Text.Json;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Dashboard.Tests;

/// <summary>Dashboard models for the tests and frames, and a fixed clock.</summary>
internal static class Samples
{
    /// <summary>The fixed "now" every sample is written against: 13 December 2026, 09:00 UTC.</summary>
    public static readonly DateTimeOffset Now = new(2026, 12, 13, 9, 0, 0, TimeSpan.Zero);

    /// <summary>The server's real section shape (doc 02 "since last seen"), counts only, with no named people.</summary>
    public const string ServerSections = """
        [
          {"title":"Awaiting you","items":[{"label":"Approvals pending","value":"2"},{"label":"Account requests","value":"0"},{"label":"Cards in Review","value":"1"},{"label":"Agents in the Psych Ward","value":"1"}]},
          {"title":"Unread and mentions","items":[{"label":"Unread GCs","value":"4"},{"label":"Unread messages","value":"37"},{"label":"Unread mentions","value":"2"}]},
          {"title":"Agents and Kanban","items":[{"label":"Agents on shift","value":"3"},{"label":"Agents resting","value":"1"},{"label":"Ready","value":"2"},{"label":"In progress","value":"3"},{"label":"Review","value":"2"},{"label":"Done since last seen","value":"4"},{"label":"Loop-guard trips since last seen","value":"1"}]},
          {"title":"Build health","items":[{"label":"Projects tracked","value":"5"},{"label":"Projects with alerts","value":"1"},{"label":"Builds in window","value":"48"},{"label":"Build pass rate","value":"92%"}]},
          {"title":"Usage today","items":[{"label":"Calls today","value":"412"},{"label":"Tokens today","value":"1240000"},{"label":"Estimated cost today","value":"$3.18 est."},{"label":"Lanes near limit","value":"1"}]},
          {"title":"Work loop","items":[{"label":"On shift","value":"3"},{"label":"Wrapping up","value":"1"},{"label":"On break","value":"0"},{"label":"On vacation","value":"1"},{"label":"Called in","value":"0"},{"label":"Last planning round","value":"2026-12-12 17:30 UTC"},{"label":"Last handover note","value":"never"}]}
        ]
        """;

    /// <summary>
    /// A realistic dashboard: five items waiting (every kind the server counts is listed, and nobody is in the Psych Ward, so no count
    /// row joins them), who did what, who works on what, a build warning and usage.
    /// </summary>
    public static string Full => "{\"sections\":" + ServerSections.Replace("""{"label":"Agents in the Psych Ward","value":"1"}""", """{"label":"Agents in the Psych Ward","value":"0"}""", StringComparison.Ordinal) + """
        ,
        "waiting":[
          {"kind":"mention","actor":"Linus Pauling","hue":6,"subject":"release planning","at":"2026-12-13T06:10:00Z"},
          {"kind":"review","actor":"Ada","hue":1,"agent":true,"subject":"the theme applier pull request","at":"2026-12-13T08:20:00Z"},
          {"kind":"approval","actor":"Charles","hue":3,"agent":true,"subject":"the staging deploy","at":"2026-12-13T08:48:00Z"},
          {"kind":"card","actor":"Alan","hue":4,"agent":true,"subject":"the Android push card","at":"2026-12-12T16:00:00Z"},
          {"kind":"decision","actor":"Grace","hue":2,"agent":true,"subject":"the release codename","at":"2026-12-13T07:00:00Z"}
        ],
        "away":[
          {"actor":"Mira Okafor","hue":5,"text":"posted 12 messages in release planning"},
          {"actor":"Ada","hue":1,"agent":true,"text":"opened 3 pull requests and merged 2"}
        ],
        "agents":[
          {"actor":"Charles","hue":3,"agent":true,"text":"is working on the staging deploy"},
          {"actor":"Ada","hue":1,"agent":true,"text":"is writing tests for the theme applier"},
          {"actor":"Grace","hue":2,"agent":true,"text":"is resting until 14:00"}
        ]}
        """;

    public const string Empty = """{"sections":[]}""";

    public static DashboardPaneViewModel Pane(string json, Func<WaitingItem, bool>? open = null) =>
        new(new PaneDescriptor(PaneKinds.Dashboard, "Dashboard", string.Empty, JsonElement.Parse(json)), open);

    public static DateTimeOffset At(string iso) => DateTimeOffset.Parse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);

    /// <summary>A clock that always reads <paramref name="now"/>.</summary>
    public sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
