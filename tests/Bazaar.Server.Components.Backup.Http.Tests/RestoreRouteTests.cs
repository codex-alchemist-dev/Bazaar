using System.Net;
using System.Text;
using Bazaar.Contracts.Restore;

namespace Bazaar.Server.Components.Backup.Http.Tests;

/// <summary>The restore routes (doc 33 "Restore rules", doc 48 sections 6 and 7) over the real wizard with fake ports.</summary>
public sealed class RestoreRouteTests(InboxFixture inbox) : IClassFixture<InboxFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<string> BodyAsync(HttpResponseMessage response) => await response.Content.ReadAsStringAsync(Ct);

    private static async Task<RestoreStatusDto> StatusOf(HttpResponseMessage response) =>
        (await System.Text.Json.JsonSerializer.DeserializeAsync(await response.Content.ReadAsStreamAsync(Ct), RestoreContractsJsonContext.Default.RestoreStatusDto, Ct))!;

    private static async Task<string> StartOkAsync(RestoreRig rig, string? restoreId = null, string? overwrite = null)
    {
        using var response = await rig.SendAsync(HttpMethod.Post, RestoreRoutes.Start, "owner", RestoreRig.StartJson(restoreId: restoreId, overwrite: overwrite));
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return (await StatusOf(response)).RestoreId;
    }

    [Fact]
    public async Task No_token_is_401_and_a_wrong_or_expired_token_is_401()
    {
        await using var rig = new RestoreRig(inbox);
        await rig.StartAsync();

        foreach (var token in new string?[] { null, "nobody", "expired" })
        {
            using var response = await rig.SendAsync(HttpMethod.Get, RestoreRoutes.Status("restore-12345"), token);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        using var start = await rig.SendAsync(HttpMethod.Post, RestoreRoutes.Start, null, RestoreRig.StartJson());
        Assert.Equal(HttpStatusCode.Unauthorized, start.StatusCode);
        Assert.Equal(0, rig.Factory.Created);
    }

    [Theory]
    [InlineData("coworker")]
    [InlineData("agent")]
    public async Task Only_the_owner_may_use_any_route(string token)
    {
        await using var rig = new RestoreRig(inbox);
        await rig.StartAsync();

        using var start = await rig.SendAsync(HttpMethod.Post, RestoreRoutes.Start, token, RestoreRig.StartJson());
        using var status = await rig.SendAsync(HttpMethod.Get, RestoreRoutes.Status("restore-12345"), token);
        using var confirm = await rig.SendAsync(HttpMethod.Post, RestoreRoutes.ConfirmWrites("restore-12345"), token, RestoreRig.ConfirmJson("restore-12345"));

        Assert.All([start, status, confirm], r => Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode));
        Assert.Equal(0, rig.Factory.Created);
    }

    [Fact]
    public async Task Without_a_factory_every_route_answers_503()
    {
        await using var rig = new RestoreRig(inbox) { RegisterFactory = false };
        await rig.StartAsync();

        using var start = await rig.SendAsync(HttpMethod.Post, RestoreRoutes.Start, "owner", RestoreRig.StartJson());
        using var status = await rig.SendAsync(HttpMethod.Get, RestoreRoutes.Status("restore-12345"), "owner");
        using var confirm = await rig.SendAsync(HttpMethod.Post, RestoreRoutes.ConfirmWrites("restore-12345"), "owner", RestoreRig.ConfirmJson("restore-12345"));

        Assert.All([start, status, confirm], r => Assert.Equal(HttpStatusCode.ServiceUnavailable, r.StatusCode));
        Assert.Contains("restore_unavailable", await BodyAsync(start), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_an_inbox_every_route_answers_503()
    {
        await using var rig = new RestoreRig(inbox);
        await rig.StartAsync(inbox: false);

        using var start = await rig.SendAsync(HttpMethod.Post, RestoreRoutes.Start, "owner", RestoreRig.StartJson());
        using var status = await rig.SendAsync(HttpMethod.Get, RestoreRoutes.Status("restore-12345"), "owner");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, start.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, status.StatusCode);
        Assert.Equal(0, rig.Factory.Created);
    }

    [Fact]
    public async Task A_missing_inbox_directory_answers_503()
    {
        await using var rig = new RestoreRig(inbox);
        await rig.StartAsync();
        rig.Options.InboxDirectory = Path.Combine(inbox.Inbox, "does-not-exist");

        using var start = await rig.SendAsync(HttpMethod.Post, RestoreRoutes.Start, "owner", RestoreRig.StartJson());

        Assert.Equal(HttpStatusCode.ServiceUnavailable, start.StatusCode);
    }

    [Theory]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("../bundle.bzrb")]
    [InlineData("a/b")]
    [InlineData("sub/bundle.bzrb")]
    [InlineData("a\\b")]
    [InlineData("..\\bundle.bzrb")]
    [InlineData("C:x")]
    [InlineData("C:\\bundle.bzrb")]
    [InlineData("C:")]
    [InlineData("/etc/passwd")]
    [InlineData("\\\\server\\share\\bundle.bzrb")]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("bundle.bzrb.")]
    [InlineData("bundle.bzrb ")]
    [InlineData(" bundle.bzrb")]
    [InlineData("bundle..bzrb")]
    [InlineData(".hidden")]
    [InlineData("%2e%2e")]
    [InlineData("bundle.bzrb\0")]
    [InlineData("bundle.bzrb::$DATA")]
    [InlineData("CON")]
    [InlineData("nul.bzrb")]
    [InlineData("LPT1.txt")]
    public async Task Bundle_names_that_are_not_plain_file_names_are_rejected(string name)
    {
        await using var rig = new RestoreRig(inbox);
        await rig.StartAsync();

        using var response = await rig.SendAsync(HttpMethod.Post, RestoreRoutes.Start, "owner", RestoreRig.StartJson(name));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, rig.Factory.Created);
    }

    [Fact]
    public async Task A_very_long_bundle_name_is_rejected()
    {
        await using var rig = new RestoreRig(inbox);
        await rig.StartAsync();

        using var response = await rig.SendAsync(HttpMethod.Post, RestoreRoutes.Start, "owner", RestoreRig.StartJson(new string('a', 5000)));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, rig.Factory.Created);
    }

    [Fact]
    public async Task A_name_at_the_length_limit_is_plain_but_a_name_over_it_is_not()
    {
        Assert.True(RestoreInbox.IsPlainName(new string('a', 128)));
        Assert.False(RestoreInbox.IsPlainName(new string('a', 129)));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task A_missing_bundle_is_404_and_names_no_path()
    {
        await using var rig = new RestoreRig(inbox);
        await rig.StartAsync();

        using var response = await rig.SendAsync(HttpMethod.Post, RestoreRoutes.Start, "owner", RestoreRig.StartJson("absent.bzrb"));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var body = await BodyAsync(response);
        Assert.Equal("{\"error\":\"bundle_not_found\"}", body);
        Assert.DoesNotContain(inbox.Inbox, body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_symlink_in_the_inbox_is_refused_even_when_it_points_at_a_real_bundle()
    {
        var outside = Path.Combine(Path.GetTempPath(), "bazaar-outside-" + Guid.CreateVersion7().ToString("N") + ".bzrb");
        File.Copy(Path.Combine(inbox.Inbox, InboxFixture.BundleName), outside);
        var link = Path.Combine(inbox.Inbox, "link.bzrb");
        try
        {
            try
            {
                File.CreateSymbolicLink(link, outside);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
            {
                return;
            }

            await using var rig = new RestoreRig(inbox);
            await rig.StartAsync();

            using var response = await rig.SendAsync(HttpMethod.Post, RestoreRoutes.Start, "owner", RestoreRig.StartJson("link.bzrb"));

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal(0, rig.Factory.Created);
        }
        finally
        {
            File.Delete(link);
            File.Delete(outside);
        }
    }

    [Fact]
    public async Task A_directory_named_like_a_bundle_is_refused()
    {
        var dir = Path.Combine(inbox.Inbox, "adir.bzrb");
        Directory.CreateDirectory(dir);
        try
        {
            await using var rig = new RestoreRig(inbox);
            await rig.StartAsync();

            using var response = await rig.SendAsync(HttpMethod.Post, RestoreRoutes.Start, "owner", RestoreRig.StartJson("adir.bzrb"));

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        finally
        {
            Directory.Delete(dir);
        }
    }

    [Fact]
    public async Task State_polling_goes_running_then_awaiting_confirmation_then_writes_enabled()
    {
        await using var rig = new RestoreRig(inbox);
        rig.Ports.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await rig.StartAsync();

        var id = await StartOkAsync(rig);
        var running = await rig.WaitForAsync(id, RestoreStateNames.Running);
        Assert.Null(running.FailedStep);
        Assert.False(rig.Ports.WritesEnabled);

        rig.Ports.Hold.SetResult();
        var awaiting = await rig.WaitForAsync(id, RestoreStateNames.AwaitingOwnerConfirmation);
        Assert.Equal(3, awaiting.AuditRowsVerified);
        Assert.False(rig.Ports.WritesEnabled);

        using var confirm = await rig.SendAsync(HttpMethod.Post, RestoreRoutes.ConfirmWrites(id), "owner", RestoreRig.ConfirmJson(id, [9, 8, 7], [4, 3]));
        Assert.Equal(HttpStatusCode.OK, confirm.StatusCode);
        Assert.Equal(RestoreStateNames.WritesEnabled, (await StatusOf(confirm)).State);
        Assert.True(rig.Ports.WritesEnabled);
        Assert.Equal(RestoreStateNames.WritesEnabled, (await rig.StatusAsync(id)).State);
    }

    [Fact]
    public async Task Confirm_passes_the_assertion_bytes_and_the_owner_through_opaquely()
    {
        await using var rig = new RestoreRig(inbox);
        await rig.StartAsync();
        var id = await StartOkAsync(rig);
        await rig.WaitForAsync(id, RestoreStateNames.AwaitingOwnerConfirmation);

        using var confirm = await rig.SendAsync(HttpMethod.Post, RestoreRoutes.ConfirmWrites(id), "owner", RestoreRig.ConfirmJson(id, [1, 2, 3, 250], [200, 100]));

        Assert.Equal(HttpStatusCode.OK, confirm.StatusCode);
        Assert.Equal<byte>([1, 2, 3, 250], rig.Ports.AssertionSeen!);
        Assert.Equal<byte>([200, 100], rig.Ports.BiometricSeen!);
        Assert.Equal(RestoreRig.Owner.ToString("D"), rig.Ports.ConfirmedBySeen);
    }

    [Fact]
    public async Task A_failed_step_reports_failed_with_a_fixed_step_and_no_wizard_text()
    {
        await using var rig = new RestoreRig(inbox);
        rig.Ports.DatabaseThrows = true;
        await rig.StartAsync();

        var id = await StartOkAsync(rig);
        var failed = await rig.WaitForAsync(id, RestoreStateNames.Failed);

        Assert.Equal("restore-database", failed.FailedStep);
        Assert.Equal("restore_failed", failed.Error);
        using var poll = await rig.SendAsync(HttpMethod.Get, RestoreRoutes.Status(id), "owner");
        var body = await BodyAsync(poll);
        Assert.DoesNotContain("secret-path", body, StringComparison.Ordinal);
        Assert.DoesNotContain("IOException", body, StringComparison.Ordinal);
        Assert.False(rig.Ports.WritesEnabled);

        // A failed restore cannot be confirmed.
        using var confirm = await rig.SendAsync(HttpMethod.Post, RestoreRoutes.ConfirmWrites(id), "owner", RestoreRig.ConfirmJson(id));
        Assert.Equal(HttpStatusCode.Conflict, confirm.StatusCode);
    }

    [Fact]
    public async Task A_second_start_while_one_runs_is_409_and_a_new_one_is_allowed_after_a_failure()
    {
        await using var rig = new RestoreRig(inbox);
        rig.Ports.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Ports.DatabaseThrows = true;
        await rig.StartAsync();
        var id = await StartOkAsync(rig);
        await rig.WaitForAsync(id, RestoreStateNames.Running);

        using var second = await rig.SendAsync(HttpMethod.Post, RestoreRoutes.Start, "owner", RestoreRig.StartJson());
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal("{\"error\":\"restore_in_progress\"}", await BodyAsync(second));
        Assert.Equal(1, rig.Factory.Created);

        rig.Ports.Hold.SetResult();
        await rig.WaitForAsync(id, RestoreStateNames.Failed);
        rig.Ports.Hold = null;
        rig.Ports.DatabaseThrows = false;

        var next = await StartOkAsync(rig);
        Assert.NotEqual(id, next);
        await rig.WaitForAsync(next, RestoreStateNames.AwaitingOwnerConfirmation);

        // A restore that waits for the owner still blocks another one.
        using var third = await rig.SendAsync(HttpMethod.Post, RestoreRoutes.Start, "owner", RestoreRig.StartJson());
        Assert.Equal(HttpStatusCode.Conflict, third.StatusCode);
    }

    [Fact]
    public async Task Confirm_for_an_unknown_restore_is_404_and_status_too()
    {
        await using var rig = new RestoreRig(inbox);
        await rig.StartAsync();

        using var confirm = await rig.SendAsync(HttpMethod.Post, RestoreRoutes.ConfirmWrites("restore-unknown"), "owner", RestoreRig.ConfirmJson("restore-unknown"));
        using var status = await rig.SendAsync(HttpMethod.Get, RestoreRoutes.Status("restore-unknown"), "owner");
        using var odd = await rig.SendAsync(HttpMethod.Get, "/restore/..%2Fx", "owner");

        Assert.Equal(HttpStatusCode.NotFound, confirm.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, status.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, odd.StatusCode);
    }

    [Fact]
    public async Task Confirm_in_the_wrong_state_is_409_and_with_another_id_in_the_body_is_400()
    {
        await using var rig = new RestoreRig(inbox);
        rig.Ports.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await rig.StartAsync();
        var id = await StartOkAsync(rig);
        await rig.WaitForAsync(id, RestoreStateNames.Running);

        using var early = await rig.SendAsync(HttpMethod.Post, RestoreRoutes.ConfirmWrites(id), "owner", RestoreRig.ConfirmJson(id));
        Assert.Equal(HttpStatusCode.Conflict, early.StatusCode);

        rig.Ports.Hold.SetResult();
        await rig.WaitForAsync(id, RestoreStateNames.AwaitingOwnerConfirmation);
        using var mismatch = await rig.SendAsync(HttpMethod.Post, RestoreRoutes.ConfirmWrites(id), "owner", RestoreRig.ConfirmJson("restore-other1"));
        Assert.Equal(HttpStatusCode.BadRequest, mismatch.StatusCode);
        Assert.False(rig.Ports.WritesEnabled);
    }

    [Fact]
    public async Task A_refused_assertion_is_403_and_leaves_the_restore_confirmable()
    {
        await using var rig = new RestoreRig(inbox);
        rig.Ports.AssertionValid = false;
        await rig.StartAsync();
        var id = await StartOkAsync(rig);
        await rig.WaitForAsync(id, RestoreStateNames.AwaitingOwnerConfirmation);

        using var refused = await rig.SendAsync(HttpMethod.Post, RestoreRoutes.ConfirmWrites(id), "owner", RestoreRig.ConfirmJson(id));
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal("{\"error\":\"confirmation_refused\"}", await BodyAsync(refused));
        Assert.False(rig.Ports.WritesEnabled);
        Assert.Equal(RestoreStateNames.AwaitingOwnerConfirmation, (await rig.StatusAsync(id)).State);

        rig.Ports.AssertionValid = true;
        using var ok = await rig.SendAsync(HttpMethod.Post, RestoreRoutes.ConfirmWrites(id), "owner", RestoreRig.ConfirmJson(id));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
    }

    [Fact]
    public async Task An_unknown_or_unfinished_recovery_case_refuses_the_confirmation()
    {
        await using var rig = new RestoreRig(inbox);
        rig.Ports.Case = null;
        await rig.StartAsync();
        var id = await StartOkAsync(rig);
        await rig.WaitForAsync(id, RestoreStateNames.AwaitingOwnerConfirmation);

        using var refused = await rig.SendAsync(HttpMethod.Post, RestoreRoutes.ConfirmWrites(id), "owner", RestoreRig.ConfirmJson(id));

        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.False(rig.Ports.WritesEnabled);
    }

    [Fact]
    public async Task Without_a_case_source_confirmation_answers_503()
    {
        await using var rig = new RestoreRig(inbox) { RegisterCaseSource = false };
        await rig.StartAsync();
        var id = await StartOkAsync(rig);
        await rig.WaitForAsync(id, RestoreStateNames.AwaitingOwnerConfirmation);

        using var response = await rig.SendAsync(HttpMethod.Post, RestoreRoutes.ConfirmWrites(id), "owner", RestoreRig.ConfirmJson(id));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.False(rig.Ports.WritesEnabled);
    }

    [Fact]
    public async Task Bad_base64_or_json_in_confirmation_is_400()
    {
        await using var rig = new RestoreRig(inbox);
        await rig.StartAsync();
        var id = await StartOkAsync(rig);
        await rig.WaitForAsync(id, RestoreStateNames.AwaitingOwnerConfirmation);

        using var b64 = await rig.SendAsync(HttpMethod.Post, RestoreRoutes.ConfirmWrites(id), "owner", $"{{\"confirmedRestoreId\":\"{id}\",\"assertion\":\"***\",\"biometricAssertion\":\"AA==\"}}");
        using var json = await rig.SendAsync(HttpMethod.Post, RestoreRoutes.ConfirmWrites(id), "owner", "{nope");

        Assert.Equal(HttpStatusCode.BadRequest, b64.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, json.StatusCode);
    }

    [Fact]
    public async Task Oversized_bodies_are_413()
    {
        await using var rig = new RestoreRig(inbox);
        await rig.StartAsync();
        var id = await StartOkAsync(rig);
        await rig.WaitForAsync(id, RestoreStateNames.AwaitingOwnerConfirmation);

        using var start = await rig.SendAsync(HttpMethod.Post, RestoreRoutes.Start, "owner", "{\"bundleName\":\"" + new string('a', 20 * 1024) + "\"}");
        using var confirm = await rig.SendAsync(HttpMethod.Post, RestoreRoutes.ConfirmWrites(id), "owner", "{\"assertion\":\"" + new string('A', 70 * 1024) + "\"}");

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, start.StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, confirm.StatusCode);
    }

    [Fact]
    public async Task A_body_over_the_cap_without_a_content_length_is_413()
    {
        await using var rig = new RestoreRig(inbox);
        await rig.StartAsync();
        using var request = new HttpRequestMessage(HttpMethod.Post, RestoreRoutes.Start)
        {
            Content = new StreamContent(new MemoryStream(Encoding.UTF8.GetBytes("{\"bundleName\":\"" + new string('a', 20 * 1024) + "\"}"))),
        };
        request.Headers.TransferEncodingChunked = true;
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "owner");

        using var response = await rig.Client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Theory]
    [InlineData("{\"bundleName\":\"bundle.bzrb\",\"recoveryCaseId\":\"case-1\"}")]
    [InlineData("{\"bundleName\":\"bundle.bzrb\",\"passphrase\":\"\",\"recoveryCaseId\":\"case-1\"}")]
    [InlineData("{\"bundleName\":\"bundle.bzrb\",\"passphrase\":\"x\"}")]
    [InlineData("[]")]
    [InlineData("not json")]
    [InlineData("{\"bundleName\":5,\"passphrase\":\"x\",\"recoveryCaseId\":\"c\"}")]
    [InlineData("{\"bundleName\":\"bundle.bzrb\",\"passphrase\":\"x\",\"recoveryCaseId\":\"c\",\"pointInTime\":\"2026-11-01T00:00:00+02:00\"}")]
    [InlineData("{\"bundleName\":\"bundle.bzrb\",\"passphrase\":\"x\",\"recoveryCaseId\":\"c\",\"restoreId\":\"../../x\"}")]
    public async Task Malformed_start_bodies_are_400_and_start_nothing(string body)
    {
        await using var rig = new RestoreRig(inbox);
        await rig.StartAsync();

        using var response = await rig.SendAsync(HttpMethod.Post, RestoreRoutes.Start, "owner", body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, rig.Factory.Created);
    }

    [Fact]
    public async Task Overwrite_consent_must_name_the_same_restore_id()
    {
        await using var rig = new RestoreRig(inbox);
        rig.Ports.Populated = true;
        await rig.StartAsync();

        using var noId = await rig.SendAsync(HttpMethod.Post, RestoreRoutes.Start, "owner", RestoreRig.StartJson(overwrite: "restore-00001"));
        using var other = await rig.SendAsync(HttpMethod.Post, RestoreRoutes.Start, "owner", RestoreRig.StartJson(restoreId: "restore-00001", overwrite: "restore-00002"));

        Assert.Equal(HttpStatusCode.BadRequest, noId.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, other.StatusCode);
        Assert.Equal(0, rig.Factory.Created);
    }

    [Fact]
    public async Task A_populated_target_is_refused_by_the_wizard_without_consent_and_restored_with_it()
    {
        await using var rig = new RestoreRig(inbox);
        rig.Ports.Populated = true;
        await rig.StartAsync();

        var refusedId = await StartOkAsync(rig, restoreId: "restore-refused");
        var refused = await rig.WaitForAsync(refusedId, RestoreStateNames.Failed);
        Assert.Equal("check-target", refused.FailedStep);

        var okId = await StartOkAsync(rig, restoreId: "restore-allowed", overwrite: "restore-allowed");
        await rig.WaitForAsync(okId, RestoreStateNames.AwaitingOwnerConfirmation);
        Assert.Contains(rig.Ports.Events, e => e.Kind == "restore.overwrite_confirmed" && e.Payload.Contains(RestoreRig.Owner.ToString("D"), StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_taken_restore_id_is_409_after_the_first_finished()
    {
        await using var rig = new RestoreRig(inbox);
        rig.Ports.DatabaseThrows = true;
        await rig.StartAsync();
        var id = await StartOkAsync(rig, restoreId: "restore-same1");
        await rig.WaitForAsync(id, RestoreStateNames.Failed);

        using var again = await rig.SendAsync(HttpMethod.Post, RestoreRoutes.Start, "owner", RestoreRig.StartJson(restoreId: "restore-same1"));

        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("{\"error\":\"restore_exists\"}", await BodyAsync(again));
    }

    [Fact]
    public async Task Finished_restores_expire_from_the_registry()
    {
        await using var rig = new RestoreRig(inbox);
        rig.Ports.DatabaseThrows = true;
        await rig.StartAsync();
        var id = await StartOkAsync(rig);
        await rig.WaitForAsync(id, RestoreStateNames.Failed);

        rig.Time.Advance(TimeSpan.FromMinutes(11));

        using var response = await rig.SendAsync(HttpMethod.Get, RestoreRoutes.Status(id), "owner");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task The_registry_is_bounded()
    {
        await using var rig = new RestoreRig(inbox);
        rig.Ports.DatabaseThrows = true;
        await rig.StartAsync();
        var ids = new List<string>();
        for (var i = 0; i < 6; i++)
        {
            var id = await StartOkAsync(rig);
            await rig.WaitForAsync(id, RestoreStateNames.Failed);
            ids.Add(id);
            rig.Time.Advance(TimeSpan.FromSeconds(1));
        }

        using var oldest = await rig.SendAsync(HttpMethod.Get, RestoreRoutes.Status(ids[0]), "owner");
        using var newest = await rig.SendAsync(HttpMethod.Get, RestoreRoutes.Status(ids[^1]), "owner");
        Assert.Equal(HttpStatusCode.NotFound, oldest.StatusCode);
        Assert.Equal(HttpStatusCode.OK, newest.StatusCode);
    }

    [Fact]
    public async Task A_factory_that_throws_answers_503_with_no_text()
    {
        await using var rig = new RestoreRig(inbox);
        rig.CreateOverride = _ => throw new InvalidOperationException("secret-detail /root/keys");
        await rig.StartAsync();

        using var response = await rig.SendAsync(HttpMethod.Post, RestoreRoutes.Start, "owner", RestoreRig.StartJson());

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var body = await BodyAsync(response);
        Assert.Equal("{\"error\":\"restore_unavailable\"}", body);
        Assert.DoesNotContain("secret-detail", rig.Logs.All, StringComparison.Ordinal);
        Assert.DoesNotContain("/root/keys", rig.Logs.All, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_factory_that_ignores_the_restore_id_answers_503()
    {
        await using var rig = new RestoreRig(inbox);
        rig.CreateOverride = _ => rig.Ports.Wizard("restore-not-asked");
        await rig.StartAsync();

        using var response = await rig.SendAsync(HttpMethod.Post, RestoreRoutes.Start, "owner", RestoreRig.StartJson());

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task The_passphrase_never_appears_in_a_response_or_a_log()
    {
        await using var rig = new RestoreRig(inbox);
        rig.Ports.DatabaseThrows = true;
        await rig.StartAsync();
        var bodies = new StringBuilder();

        using (var ok = await rig.SendAsync(HttpMethod.Post, RestoreRoutes.Start, "owner", RestoreRig.StartJson()))
        {
            bodies.Append(await BodyAsync(ok));
            var id = (await StatusOf(ok)).RestoreId;
            await rig.WaitForAsync(id, RestoreStateNames.Failed);
            using var status = await rig.SendAsync(HttpMethod.Get, RestoreRoutes.Status(id), "owner");
            bodies.Append(await BodyAsync(status));
            using var confirm = await rig.SendAsync(HttpMethod.Post, RestoreRoutes.ConfirmWrites(id), "owner", RestoreRig.ConfirmJson(id));
            bodies.Append(await BodyAsync(confirm));
        }

        // Error paths that see the body: malformed, wrong name, bad overwrite, wrong caller, over the cap.
        var withPass = "{\"bundleName\":\"../x\",\"passphrase\":\"" + InboxFixture.Passphrase + "\",\"recoveryCaseId\":\"c\"";
        foreach (var (token, body) in new (string, string)[]
        {
            ("owner", withPass + "}"),
            ("owner", withPass),
            ("owner", RestoreRig.StartJson("nope.bzrb")),
            ("owner", RestoreRig.StartJson(restoreId: "restore-00001", overwrite: "restore-00002")),
            ("coworker", RestoreRig.StartJson()),
            ("owner", withPass + ",\"pad\":\"" + new string('a', 20000) + "\"}"),
        })
        {
            using var response = await rig.SendAsync(HttpMethod.Post, RestoreRoutes.Start, token, body);
            bodies.Append(await BodyAsync(response));
        }

        var all = bodies.ToString();
        Assert.DoesNotContain(InboxFixture.Passphrase, all, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-path", all, StringComparison.Ordinal);
        Assert.DoesNotContain(inbox.Inbox, all, StringComparison.Ordinal);

        var logs = rig.Logs.All;
        Assert.DoesNotContain(InboxFixture.Passphrase, logs, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-path", logs, StringComparison.Ordinal);
        Assert.DoesNotContain(inbox.Inbox, logs, StringComparison.Ordinal);

        // The wizard's own audit carries ids and step names only.
        string audit;
        lock (rig.Ports.Events)
        {
            audit = string.Join('\n', rig.Ports.Events.Select(e => e.Payload));
        }

        Assert.DoesNotContain(InboxFixture.Passphrase, audit, StringComparison.Ordinal);
    }

    [Fact]
    public void The_start_dto_never_prints_the_passphrase()
    {
        var dto = new RestoreStartDto("b", InboxFixture.Passphrase, "c");

        Assert.DoesNotContain(InboxFixture.Passphrase, dto.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void The_start_parser_clears_the_passphrase_buffer_on_dispose()
    {
        var body = RestoreStartBody.Parse(Encoding.UTF8.GetBytes("{\"bundleName\":\"b.bzrb\",\"passphrase\":\"p\\u00e4ss\\\"x\",\"recoveryCaseId\":\"c\"}"));

        Assert.NotNull(body);
        Assert.True(body.HasPassphrase);
        Assert.Equal("päss\"x", body.TakePassphrase());
        Assert.False(body.HasPassphrase);
        body.Dispose();
    }
}
