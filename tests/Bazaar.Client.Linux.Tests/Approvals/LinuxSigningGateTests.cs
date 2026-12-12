using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Approvals;
using Bazaar.Client.DeviceApproval;
using Bazaar.Client.GitGui.Merge;
using Bazaar.Client.Linux.Approvals;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.DeviceApproval.Linux;
using Bazaar.DeviceApproval.Linux.Tests;

namespace Bazaar.Client.Linux.Tests.Approvals;

/// <summary>
/// The Linux signing gate end to end (doc 32 section 5a.2): a real TPM 2.0 key (swtpm), the real confirm dialog, the real merge approver
/// from the shared composition, and the server's own signature verifier on what comes out. Screens go to BAZAAR_SCREENSHOT_DIR.
/// </summary>
public sealed class LinuxSigningGateTests(SwtpmFixture tpm) : IClassFixture<SwtpmFixture>
{
    private static readonly Guid _human = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid _device = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly MergeApprovalRequest _request = new("github", "codex-alchemist-dev/Bazaar", 2774, new string('a', 40), "docs(32): Linux approval key (#2774)");

    private sealed class Identity : IOwnerMergeIdentity
    {
        public Guid HumanId => _human;

        public string SignOff => "Signed-off-by: Owner <owner@example.invalid>";
    }

    private sealed class Registry(byte[] spki) : IOwnerKeyRegistry
    {
        public Task<OwnerDeviceKey?> FindAsync(string deviceId, CancellationToken ct = default) =>
            Task.FromResult<OwnerDeviceKey?>(deviceId == _device.ToString("D") ? new OwnerDeviceKey(_human.ToString("D"), deviceId, spki) : null);
    }

    private static async Task<(Window Owner, Func<Window?> Find)> OpenOwnerAsync()
    {
        var owner = new Window { Width = 900, Height = 600, Content = new TextBlock { Text = "Pull request #2774: docs(32): Linux approval key", Margin = new Avalonia.Thickness(24) } };
        owner.Show();
        await Task.Yield();
        return (owner, () => owner);
    }

    private static IOwnerMergeApprover Approver(IDeviceApprovalPlatform platform) =>
        new PaneModuleContext().WithOwnerMergeApprover(platform, new Identity(), _device).Get<IOwnerMergeApprover>()!;

    private static void Save(Window window, string name)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        using var bitmap = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("The headless platform produced no frame.");
        var colours = new HashSet<int>();
        using (var locked = bitmap.Lock())
        {
            for (var y = 0; y < locked.Size.Height; y += 3)
            {
                for (var x = 0; x < locked.Size.Width; x += 3)
                {
                    colours.Add(System.Runtime.InteropServices.Marshal.ReadInt32(locked.Address, (y * locked.RowBytes) + (x * 4)));
                }
            }
        }

        Assert.True(colours.Count > 8, $"The {name} screen rendered blank ({colours.Count} colours).");
        if (Environment.GetEnvironmentVariable("BAZAAR_SCREENSHOT_DIR") is { Length: > 0 } directory)
        {
            Directory.CreateDirectory(directory);
            using var file = File.Create(Path.Combine(directory, name + ".png"));
            bitmap.Save(file, new PngBitmapEncoderOptions());
        }
    }

    private static async Task<Window> WaitForDialogAsync(Window owner)
    {
        for (var i = 0; i < 200; i++)
        {
            if (FindDialog(owner) is { } found)
            {
                return found;
            }

            await Task.Delay(25);
            Dispatcher.UIThread.RunJobs();
        }

        throw new TimeoutException("The confirm dialog never opened.");
    }

    private static Button Button(Window dialog, string name) =>
        dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Name == name);

    private static Window? FindDialog(Window owner) => owner.OwnedWindows.Count > 0 ? owner.OwnedWindows[0] : null;

    [AvaloniaFact]
    public async Task The_owner_approves_on_linux_and_the_server_verifier_accepts_the_tpm_signature()
    {
        Assert.SkipUnless(tpm.Options is not null, "swtpm and tpm2-tools are not installed.");
        LinuxTheme.ApplyAtStart([], _ => null, _ => { });
        var runner = new SystemTpmToolRunner(tpm.Options!);
        var key = await new TpmApprovalKeyProvisioner(runner, tpm.Options).ProvisionAsync("owner-approval", new byte[32], TestContext.Current.CancellationToken);
        var (owner, find) = await OpenOwnerAsync();
        var platform = new LinuxDeviceApprovalPlatform(new ApprovalConfirmDialog(find), tpm.Options!);

        var pending = Approver(platform).ApproveAsync(_request, TestContext.Current.CancellationToken);
        var dialog = await WaitForDialogAsync(owner);
        Save(dialog, "linux-signing-confirm");
        Button(dialog, "ApproveButton").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        var result = await pending;

        Assert.Equal(MergeApprovalOutcome.Approved, result.Outcome);
        var approval = result.Merge!.Approval;
        var payload = new OwnerPayload(
            approval.Action, approval.ApprovalId, Convert.FromBase64String(approval.ArgsHashBase64), approval.HeadSha, approval.HumanId, approval.DeviceId,
            approval.IssuedAt, approval.ExpiresAt, Convert.FromBase64String(approval.NonceBase64));
        var verifier = new OwnerSignatureVerifier(new Registry(key.PublicKeySpki), new InMemoryOwnerNonceStore());

        var verdict = await verifier.VerifyAsync(payload, Convert.FromBase64String(approval.SignatureBase64), DateTimeOffset.UtcNow, TestContext.Current.CancellationToken);

        Assert.Equal(OwnerSignatureVerdict.Valid, verdict);
        // The same approval cannot be replayed, and a changed head breaks the signature.
        Assert.Equal(
            OwnerSignatureVerdict.NonceReplayed,
            await verifier.VerifyAsync(payload, Convert.FromBase64String(approval.SignatureBase64), DateTimeOffset.UtcNow, TestContext.Current.CancellationToken));
        var tampered = payload with { HeadSha = new string('b', 40) };
        Assert.NotEqual(
            OwnerSignatureVerdict.Valid,
            await new OwnerSignatureVerifier(new Registry(key.PublicKeySpki), new InMemoryOwnerNonceStore())
                .VerifyAsync(tampered, Convert.FromBase64String(approval.SignatureBase64), DateTimeOffset.UtcNow, TestContext.Current.CancellationToken));
        owner.Close();
    }

    [AvaloniaFact]
    public async Task Cancel_signs_nothing()
    {
        Assert.SkipUnless(tpm.Options is not null, "swtpm and tpm2-tools are not installed.");
        await new TpmApprovalKeyProvisioner(new SystemTpmToolRunner(tpm.Options!), tpm.Options).ProvisionAsync("owner-approval", new byte[32], TestContext.Current.CancellationToken);
        var (owner, find) = await OpenOwnerAsync();
        var platform = new LinuxDeviceApprovalPlatform(new ApprovalConfirmDialog(find), tpm.Options!);

        var pending = Approver(platform).ApproveAsync(_request, TestContext.Current.CancellationToken);
        var dialog = await WaitForDialogAsync(owner);
        Button(dialog, "CancelButton").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        var result = await pending;

        Assert.Equal(MergeApprovalOutcome.Cancelled, result.Outcome);
        Assert.Null(result.Merge);
        owner.Close();
    }

    [AvaloniaFact]
    public async Task Closing_the_dialog_cancels_too()
    {
        Assert.SkipUnless(tpm.Options is not null, "swtpm and tpm2-tools are not installed.");
        await new TpmApprovalKeyProvisioner(new SystemTpmToolRunner(tpm.Options!), tpm.Options).ProvisionAsync("owner-approval", new byte[32], TestContext.Current.CancellationToken);
        var (owner, find) = await OpenOwnerAsync();
        var platform = new LinuxDeviceApprovalPlatform(new ApprovalConfirmDialog(find), tpm.Options!);

        var pending = Approver(platform).ApproveAsync(_request, TestContext.Current.CancellationToken);
        (await WaitForDialogAsync(owner)).Close();
        var result = await pending;

        Assert.Equal(MergeApprovalOutcome.Cancelled, result.Outcome);
        owner.Close();
    }

    [AvaloniaFact]
    public async Task With_no_key_in_the_tpm_the_card_says_unavailable_and_no_dialog_opens()
    {
        Assert.SkipUnless(tpm.Options is not null, "swtpm and tpm2-tools are not installed.");
        var empty = tpm.Options! with { Handle = "0x81010B77" };
        var (owner, find) = await OpenOwnerAsync();
        var platform = new LinuxDeviceApprovalPlatform(new ApprovalConfirmDialog(find), empty);

        var result = await Approver(platform).ApproveAsync(_request, TestContext.Current.CancellationToken);

        Assert.Equal(MergeApprovalOutcome.Unavailable, result.Outcome);
        Assert.Empty(owner.OwnedWindows);
        owner.Close();
    }

    [AvaloniaFact]
    public async Task With_no_window_to_show_over_the_confirm_step_is_unavailable_and_signs_nothing()
    {
        Assert.SkipUnless(tpm.Options is not null, "swtpm and tpm2-tools are not installed.");
        await new TpmApprovalKeyProvisioner(new SystemTpmToolRunner(tpm.Options!), tpm.Options).ProvisionAsync("owner-approval", new byte[32], TestContext.Current.CancellationToken);
        var platform = new LinuxDeviceApprovalPlatform(new ApprovalConfirmDialog(() => null), tpm.Options!);

        var result = await Approver(platform).ApproveAsync(_request, TestContext.Current.CancellationToken);

        Assert.Equal(MergeApprovalOutcome.Unavailable, result.Outcome);
        Assert.Null(result.Merge);
    }

    [Fact]
    public void A_bad_handle_setting_keeps_the_shipped_handle()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux only.");
        var platform = LinuxDeviceApprovalPlatform.TryCreate(new ApprovalConfirmDialog(() => null), name => name == "BAZAAR_APPROVAL_TPM_HANDLE" ? "-c 0x1; id" : null);

        Assert.NotNull(platform);
        Assert.False(TpmApprovalOptions.IsValidHandle("-c 0x1; id"));
        Assert.True(TpmApprovalOptions.IsValidHandle("0x81010B2A"));
        Assert.True(TpmApprovalOptions.IsValidHandle("0x8101ab2a"));
        Assert.False(TpmApprovalOptions.IsValidHandle("0x8101ZZ2A"));
    }
}
