using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Bazaar.Client.Focus;
using Bazaar.Client.Shell;
using Bazaar.Contracts.Modules;
using Bazaar.Ex.Head;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Ex.Tests;

/// <summary>
/// A command that kept a conflict alias (doc 41 principle 6, DECIDED: the choice is stored as a remap) and also has a primary remap:
/// moving the primary back to its default on the remap screen drops the primary remap and keeps the alias.
/// </summary>
public class MnemonicAliasRemapHeadlessTests
{
    private static readonly ClientCommandContribution[] _module = [new("builds.dash", "Build dashboard", "bdash", ["dashboard"])];

    private static string NewPath() => Path.Combine(Path.GetTempPath(), "bazaar-alias-remap", Guid.NewGuid().ToString("N") + ".json");

    private static async Task UntilAsync(Func<bool> done)
    {
        for (var i = 0; i < 500 && !done(); i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        Dispatcher.UIThread.RunJobs();
        Assert.True(done());
    }

    [AvaloniaFact]
    public async Task Moving_the_primary_back_to_its_default_keeps_the_kept_alias_and_drops_the_old_remap()
    {
        var path = NewPath();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(
            path,
            """{"version":1,"overrides":[{"commandId":"builds.dash","mnemonic":"dashboard","alias":true},{"commandId":"builds.dash","mnemonic":"bx"}]}""",
            TestContext.Current.CancellationToken);
        try
        {
            var targets = new MnemonicKeyTargets(new RegionMap(), new StatusBarModel()) { Time = new FakeTimeProvider() };
            var window = new Window { Width = 1200, Height = 800, Content = new TextBlock { Text = "Chat" } };
            window.Show();
            var host = await MnemonicHeadHost.AttachAsync(window, path, targets, _module, ct: TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("bx", host.Runtime.Rows.Single(r => r.CommandId == "builds.dash" && !r.Alias).Mnemonic);

            host.OpenRemap("builds.dash");
            Dispatcher.UIThread.RunJobs();
            window.KeyTextInput("bdash");
            Dispatcher.UIThread.RunJobs();
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.None, null);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal("'Build dashboard' is saved.", host.RemapScreen!.Status);
            await UntilAsync(() => host.Runtime.Document.Overrides.All(o => o.Alias));
            Assert.Equal([new MnemonicOverride("builds.dash", "dashboard", true)], host.Runtime.Document.Overrides);
            Assert.Equal("bdash", host.Runtime.Rows.Single(r => r.CommandId == "builds.dash" && !r.Alias).Mnemonic);
            Assert.DoesNotContain(host.Runtime.Session!.Effective, a => a.Mnemonic == "bx");
            Assert.Contains(host.Runtime.Session.Effective, a => a.Mnemonic == "dashboard" && a.CommandId == "builds.dash");
            var saved = await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken);
            Assert.DoesNotContain("bx", saved, StringComparison.Ordinal);
            host.Dispose();
            window.Close();
        }
        finally
        {
            File.Delete(path);
        }
    }
}
