using System.Net;
using Bazaar.Server.Mail.BuiltIn.Tests.Support;

namespace Bazaar.Server.Mail.BuiltIn.Tests;

/// <summary>The IMAP read side, one command at a time, over in-memory pipes (doc 22, WP9).</summary>
public class ImapSessionTests
{
    internal const string Mail1 = "From: Carol <carol@example.test>\r\nTo: alice@bazaar.test\r\nSubject: Hello world\r\nMessage-Id: <1@x>\r\n\r\nBody one\r\n";
    internal const string Mail2 = "From: dave@example.test\r\nTo: alice@bazaar.test\r\nSubject: Invoice\r\n\r\nBody two\r\n";

    [Fact]
    public async Task The_greeting_names_the_capabilities_and_offers_no_starttls()
    {
        await using var h = new SessionHarness();

        var greeting = await h.StartAsync();
        var capability = await h.CommandAsync("a", "CAPABILITY");
        var starttls = await h.CommandAsync("b", "STARTTLS");

        Assert.StartsWith("* OK [CAPABILITY IMAP4rev1 AUTH=PLAIN", greeting, StringComparison.Ordinal);
        Assert.DoesNotContain("STARTTLS", greeting, StringComparison.Ordinal);
        Assert.Contains("* CAPABILITY IMAP4rev1 AUTH=PLAIN SASL-IR LITERAL- IDLE", capability);
        Assert.StartsWith("b NO [CANNOT]", starttls[^1], StringComparison.Ordinal);
        await h.FinishAsync();
    }

    [Fact]
    public async Task Login_and_authenticate_plain_are_refused_when_the_connection_is_not_tls()
    {
        await using var h = new SessionHarness(tls: false);
        var greeting = await h.StartAsync();
        var secret = await h.SecretAsync("alice");

        var login = await h.CommandAsync("a", $"LOGIN alice@bazaar.test {secret}");
        var plain = await h.CommandAsync("b", "AUTHENTICATE PLAIN " + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("\0alice@bazaar.test\0" + secret)));

        Assert.Contains("LOGINDISABLED", greeting, StringComparison.Ordinal);
        Assert.StartsWith("a NO [PRIVACYREQUIRED]", login[^1], StringComparison.Ordinal);
        Assert.StartsWith("b NO [PRIVACYREQUIRED]", plain[^1], StringComparison.Ordinal);
        Assert.Empty(h.Authenticator.Remotes);
        await h.FinishAsync();
    }

    [Fact]
    public async Task Login_with_a_good_app_password_works_and_a_wrong_one_does_not_say_why()
    {
        await using var h = new SessionHarness();
        await h.StartAsync();
        var secret = await h.SecretAsync("alice");

        var wrongPassword = await h.CommandAsync("a", "LOGIN alice@bazaar.test nope");
        var unknownUser = await h.CommandAsync("b", "LOGIN ghost@bazaar.test " + secret);
        var good = await h.CommandAsync("c", $"LOGIN alice@bazaar.test {secret}");

        Assert.Equal("a NO [AUTHENTICATIONFAILED] Authentication failed", wrongPassword[^1]);
        Assert.Equal("b NO [AUTHENTICATIONFAILED] Authentication failed", unknownUser[^1]);
        Assert.StartsWith("c OK", good[^1], StringComparison.Ordinal);
        Assert.DoesNotContain(secret, string.Join("\n", wrongPassword.Concat(unknownUser).Concat(good)), StringComparison.Ordinal);
        await h.FinishAsync();
    }

    [Fact]
    public async Task Authenticate_plain_works_with_an_initial_response_and_with_a_continuation()
    {
        await using var h = new SessionHarness();
        await h.StartAsync();
        var secret = await h.SecretAsync("alice");
        var blob = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"\0alice@bazaar.test\0{secret}"));

        var inline = await h.CommandAsync("a", "AUTHENTICATE PLAIN " + blob);

        Assert.StartsWith("a OK", inline[^1], StringComparison.Ordinal);

        await using var second = new SessionHarness();
        await second.StartAsync();
        var secret2 = await second.SecretAsync("alice");
        await second.Client.SendLineAsync("a AUTHENTICATE PLAIN");
        Assert.Equal("+ ", await second.Client.ReadLineAsync());
        await second.Client.SendLineAsync(Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"\0alice@bazaar.test\0{secret2}")));
        var done = await second.Client.ReadUntilTaggedAsync("a");

        Assert.StartsWith("a OK", done[^1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_cancelled_or_malformed_authenticate_is_bad_and_another_mechanism_is_refused()
    {
        await using var h = new SessionHarness();
        await h.StartAsync();

        await h.Client.SendLineAsync("a AUTHENTICATE PLAIN");
        await h.Client.ReadLineAsync();
        await h.Client.SendLineAsync("*");
        var cancelled = await h.Client.ReadUntilTaggedAsync("a");
        var junk = await h.CommandAsync("b", "AUTHENTICATE PLAIN !!!notbase64!!!");
        var other = await h.CommandAsync("c", "AUTHENTICATE CRAM-MD5");

        Assert.StartsWith("a BAD", cancelled[^1], StringComparison.Ordinal);
        Assert.StartsWith("b BAD", junk[^1], StringComparison.Ordinal);
        Assert.StartsWith("c NO [CANNOT]", other[^1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Five_failed_logins_close_the_connection()
    {
        await using var h = new SessionHarness();
        await h.StartAsync();

        List<string> last = [];
        for (var i = 1; i <= 5; i++)
        {
            last = await h.CommandAsync("t" + i, "LOGIN alice@bazaar.test wrong");
        }

        Assert.Contains("* BYE Too many failed logins", last);
        Assert.True(await h.Client.IsClosedAsync());
        await h.Run.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task An_address_over_its_hourly_failure_limit_is_refused_even_with_the_right_password()
    {
        await using var h = new SessionHarness(ImapListenerOptions.Create(IPAddress.Loopback, 0, authFailuresPerIpPerHour: 2));
        await h.StartAsync();
        var secret = await h.SecretAsync("alice");
        await h.CommandAsync("a", "LOGIN alice@bazaar.test wrong");
        await h.CommandAsync("b", "LOGIN alice@bazaar.test wrong");

        var blocked = await h.CommandAsync("c", $"LOGIN alice@bazaar.test {secret}");

        Assert.StartsWith("c NO [AUTHENTICATIONFAILED]", blocked[^1], StringComparison.Ordinal);
        // A blocked address is not even asked: the authenticator saw only the two real attempts.
        Assert.Equal(2, h.Authenticator.Remotes.Count);
        await h.FinishAsync();
    }

    [Fact]
    public async Task Nothing_but_the_basics_works_before_login()
    {
        await using var h = new SessionHarness();
        await h.StartAsync();

        var list = await h.CommandAsync("a", "LIST \"\" *");
        var select = await h.CommandAsync("b", "SELECT INBOX");
        var noop = await h.CommandAsync("c", "NOOP");

        Assert.StartsWith("a BAD", list[^1], StringComparison.Ordinal);
        Assert.StartsWith("b BAD", select[^1], StringComparison.Ordinal);
        Assert.StartsWith("c OK", noop[^1], StringComparison.Ordinal);
        await h.FinishAsync();
    }

    [Fact]
    public async Task List_shows_only_the_two_fixed_folders_and_lsub_the_same()
    {
        await using var h = new SessionHarness();
        await h.LoginAsync();

        var list = await h.CommandAsync("a", "LIST \"\" *");
        var lsub = await h.CommandAsync("b", "LSUB \"\" \"*\"");
        var root = await h.CommandAsync("c", "LIST \"\" \"\"");
        var sent = await h.CommandAsync("d", "LIST \"\" S%");
        var none = await h.CommandAsync("e", "LIST \"\" \"../bob/*\"");

        Assert.Equal(["* LIST (\\HasNoChildren) \"/\" INBOX", "* LIST (\\HasNoChildren) \"/\" Sent"], list.Where(l => l.StartsWith("* LIST", StringComparison.Ordinal)).ToArray());
        Assert.Equal(2, lsub.Count(l => l.StartsWith("* LSUB", StringComparison.Ordinal)));
        Assert.Contains("* LIST (\\Noselect) \"/\" \"\"", root);
        Assert.Equal(["* LIST (\\HasNoChildren) \"/\" Sent"], sent.Where(l => l.StartsWith("* LIST", StringComparison.Ordinal)).ToArray());
        Assert.DoesNotContain(none, l => l.StartsWith("* LIST", StringComparison.Ordinal));
        await h.FinishAsync();
    }

    [Fact]
    public async Task Select_reports_counts_uidvalidity_and_uidnext_and_examine_is_read_only()
    {
        await using var h = new SessionHarness();
        h.Read.Add(h.AliceId, Mail1);
        h.Read.Add(h.AliceId, Mail2);
        await h.LoginAsync();

        var select = await h.CommandAsync("a", "SELECT INBOX");
        var examine = await h.CommandAsync("b", "EXAMINE inbox");
        var status = await h.CommandAsync("c", "STATUS INBOX (MESSAGES UIDNEXT UIDVALIDITY UNSEEN RECENT)");
        var missing = await h.CommandAsync("d", "SELECT Trash");

        Assert.Contains("* 2 EXISTS", select);
        Assert.Contains("* OK [UIDVALIDITY 4242] UIDs valid", select);
        Assert.Contains("* OK [UIDNEXT 3] Predicted next UID", select);
        Assert.Contains("* OK [UNSEEN 1] First unseen message", select);
        Assert.StartsWith("a OK [READ-WRITE]", select[^1], StringComparison.Ordinal);
        Assert.StartsWith("b OK [READ-ONLY]", examine[^1], StringComparison.Ordinal);
        Assert.Contains("* STATUS INBOX (MESSAGES 2 UIDNEXT 3 UIDVALIDITY 4242 UNSEEN 2 RECENT 0)", status);
        Assert.StartsWith("d NO [NONEXISTENT]", missing[^1], StringComparison.Ordinal);
        await h.FinishAsync();
    }

    [Fact]
    public async Task Fetch_returns_flags_uid_size_internaldate_and_the_message_parts()
    {
        await using var h = new SessionHarness();
        var uid = h.Read.Add(h.AliceId, Mail1);
        await h.LoginAsync();
        await h.CommandAsync("s", "SELECT INBOX");

        var fast = await h.CommandAsync("a", "FETCH 1 (UID FLAGS RFC822.SIZE INTERNALDATE)");
        var full = await h.CommandAsync("b", "UID FETCH 1 BODY.PEEK[]");
        var header = await h.CommandAsync("c", "FETCH 1 BODY.PEEK[HEADER]");
        var text = await h.CommandAsync("d", "FETCH 1 (BODY.PEEK[TEXT])");
        var partial = await h.CommandAsync("e", "FETCH 1 BODY.PEEK[]<0.4>");
        var fields = await h.CommandAsync("f", "FETCH 1 BODY.PEEK[HEADER.FIELDS (Subject)]");

        Assert.Contains($"* 1 FETCH (UID {uid} FLAGS () RFC822.SIZE {Mail1.Length} INTERNALDATE \"30-Nov-2026 12:00:00 +0000\")", fast);
        Assert.Contains("<literal>" + Mail1, full);
        Assert.Contains("* 1 FETCH (UID 1 BODY[] {" + Mail1.Length + "}", full);
        Assert.Contains("<literal>" + Mail1[..(Mail1.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4)], header);
        Assert.Contains("<literal>Body one\r\n", text);
        Assert.Contains("* 1 FETCH (BODY[]<0> {4}", partial);
        Assert.Contains("<literal>From", partial);
        Assert.Contains("<literal>Subject: Hello world\r\n\r\n", fields);
        Assert.Equal(MailMarks.None, h.Read.FlagsOf(h.AliceId, uid));
        await h.FinishAsync();
    }

    [Fact]
    public async Task Fetching_a_body_without_peek_sets_seen_and_a_read_only_folder_does_not()
    {
        await using var h = new SessionHarness();
        var uid1 = h.Read.Add(h.AliceId, Mail1);
        var uid2 = h.Read.Add(h.AliceId, Mail2);
        await h.LoginAsync();
        await h.CommandAsync("s", "EXAMINE INBOX");
        var examined = await h.CommandAsync("a", "FETCH 1 BODY[]");
        await h.CommandAsync("s2", "SELECT INBOX");

        var selected = await h.CommandAsync("b", "FETCH 2 BODY[]");

        Assert.DoesNotContain(examined, l => l.Contains("\\Seen", StringComparison.Ordinal));
        Assert.Equal(MailMarks.None, h.Read.FlagsOf(h.AliceId, uid1));
        Assert.Contains(selected, l => l.StartsWith("* 2 FETCH (FLAGS (\\Seen) BODY[]", StringComparison.Ordinal));
        Assert.Equal(MailMarks.Seen, h.Read.FlagsOf(h.AliceId, uid2));
        await h.FinishAsync();
    }

    [Fact]
    public async Task Unsupported_fetch_items_get_no_and_syntax_errors_get_bad()
    {
        await using var h = new SessionHarness();
        h.Read.Add(h.AliceId, Mail1);
        await h.LoginAsync();
        await h.CommandAsync("s", "SELECT INBOX");

        var envelope = await h.CommandAsync("a", "FETCH 1 ENVELOPE");  // built since the structure work package
        var part = await h.CommandAsync("b", "FETCH 1 BODY.PEEK[1.MIME]");
        var bad = await h.CommandAsync("c", "FETCH banana (FLAGS)");
        var empty = await h.CommandAsync("d", "FETCH 1 ()");

        Assert.StartsWith("a OK", envelope[^1], StringComparison.Ordinal);
        Assert.StartsWith("b NO [CANNOT]", part[^1], StringComparison.Ordinal);
        Assert.StartsWith("c BAD", bad[^1], StringComparison.Ordinal);
        Assert.StartsWith("d BAD", empty[^1], StringComparison.Ordinal);
        await h.FinishAsync();
    }

    [Fact]
    public async Task A_fetch_over_the_message_cap_is_refused_and_a_body_fetch_has_a_lower_cap()
    {
        await using var h = new SessionHarness(ImapListenerOptions.Create(IPAddress.Loopback, 0, maxFetchMessages: 3));
        for (var i = 0; i < 5; i++)
        {
            h.Read.Add(h.AliceId, Mail1);
        }

        await h.LoginAsync();
        await h.CommandAsync("s", "SELECT INBOX");

        var ok = await h.CommandAsync("a", "FETCH 1:3 FLAGS");
        var over = await h.CommandAsync("b", "FETCH 1:* FLAGS");
        var bodies = await h.CommandAsync("c", "FETCH 1:4 BODY.PEEK[]");

        Assert.StartsWith("a OK", ok[^1], StringComparison.Ordinal);
        Assert.StartsWith("b NO [LIMIT]", over[^1], StringComparison.Ordinal);
        Assert.StartsWith("c NO [LIMIT]", bodies[^1], StringComparison.Ordinal);
        Assert.Equal(50, ImapListenerOptions.Create(IPAddress.Loopback, 0).MaxFetchBodies);
        await h.FinishAsync();
    }

    [Fact]
    public async Task Search_supports_the_basic_keys_and_uid_search_answers_uids()
    {
        await using var h = new SessionHarness();
        h.Read.Add(h.AliceId, Mail1, from: "carol@example.test", date: new DateTimeOffset(2026, 1, 10, 0, 0, 0, TimeSpan.Zero));
        h.Read.Add(h.AliceId, Mail2, from: "dave@example.test", date: new DateTimeOffset(2026, 3, 10, 0, 0, 0, TimeSpan.Zero));
        await h.LoginAsync();
        await h.CommandAsync("s", "SELECT INBOX");
        await h.CommandAsync("m", "STORE 1 +FLAGS (\\Seen)");

        Assert.Contains("* SEARCH 1 2", await h.CommandAsync("a", "SEARCH ALL"));
        Assert.Contains("* SEARCH 1", await h.CommandAsync("b", "SEARCH SEEN"));
        Assert.Contains("* SEARCH 2", await h.CommandAsync("c", "SEARCH UNSEEN"));
        Assert.Contains("* SEARCH 2", await h.CommandAsync("d", "SEARCH FROM dave"));
        Assert.Contains("* SEARCH 1", await h.CommandAsync("e", "SEARCH SUBJECT \"hello\""));
        Assert.Contains("* SEARCH 2", await h.CommandAsync("f", "SEARCH SINCE 1-Feb-2026"));
        Assert.Contains("* SEARCH 1", await h.CommandAsync("g", "SEARCH BEFORE 1-Feb-2026"));
        Assert.Contains("* SEARCH 2", await h.CommandAsync("h", "UID SEARCH UID 2:*"));
        Assert.Contains("* SEARCH 1", await h.CommandAsync("i", $"SEARCH LARGER {Mail2.Length}"));
        Assert.Contains("* SEARCH 2", await h.CommandAsync("j", $"SEARCH SMALLER {Mail1.Length}"));
        Assert.Contains("* SEARCH 2", await h.CommandAsync("k", "SEARCH (UNSEEN FROM \"example\")"));
        Assert.Contains("* SEARCH", await h.CommandAsync("l", "SEARCH SUBJECT nothing-like-this"));
        Assert.StartsWith("m1 NO [CANNOT]", (await h.CommandAsync("m1", "SEARCH OR SEEN UNSEEN"))[^1], StringComparison.Ordinal);
        Assert.StartsWith("m2 BAD", (await h.CommandAsync("m2", "SEARCH SINCE yesterday"))[^1], StringComparison.Ordinal);
        await h.FinishAsync();
    }

    [Fact]
    public async Task Search_accepts_a_literal_and_a_charset()
    {
        await using var h = new SessionHarness();
        h.Read.Add(h.AliceId, Mail1);
        await h.LoginAsync();
        await h.CommandAsync("s", "SELECT INBOX");

        await h.Client.SendLineAsync("a SEARCH CHARSET UTF-8 SUBJECT {5}");
        Assert.Equal("+ Ready for literal data", await h.Client.ReadLineAsync());
        await h.Client.SendLineAsync("Hello");
        var reply = await h.Client.ReadUntilTaggedAsync("a");

        Assert.Contains("* SEARCH 1", reply);
        await h.FinishAsync();
    }

    [Fact]
    public async Task Store_changes_flags_and_they_persist_across_a_new_select()
    {
        await using var h = new SessionHarness();
        var uid = h.Read.Add(h.AliceId, Mail1);
        await h.LoginAsync();
        await h.CommandAsync("s", "SELECT INBOX");

        var add = await h.CommandAsync("a", "STORE 1 +FLAGS (\\Seen \\Flagged)");
        var remove = await h.CommandAsync("b", "STORE 1 -FLAGS (\\Flagged)");
        var replace = await h.CommandAsync("c", "UID STORE 1 FLAGS (\\Answered)");
        var silent = await h.CommandAsync("d", "STORE 1 +FLAGS.SILENT (\\Draft)");
        await h.CommandAsync("s2", "SELECT INBOX");
        var fetch = await h.CommandAsync("e", "FETCH 1 FLAGS");

        Assert.Contains("* 1 FETCH (FLAGS (\\Seen \\Flagged))", add);
        Assert.Contains("* 1 FETCH (FLAGS (\\Seen))", remove);
        Assert.Contains("* 1 FETCH (UID 1 FLAGS (\\Answered))", replace);
        Assert.DoesNotContain(silent, l => l.StartsWith("* 1 FETCH", StringComparison.Ordinal));
        Assert.Contains("* 1 FETCH (FLAGS (\\Answered \\Draft))", fetch);
        Assert.Equal(MailMarks.Answered | MailMarks.Draft, h.Read.FlagsOf(h.AliceId, uid));
        await h.FinishAsync();
    }

    [Fact]
    public async Task Store_refuses_keywords_a_read_only_folder_and_bad_syntax()
    {
        await using var h = new SessionHarness();
        h.Read.Add(h.AliceId, Mail1);
        await h.LoginAsync();
        await h.CommandAsync("e", "EXAMINE INBOX");

        var readOnly = await h.CommandAsync("a", "STORE 1 +FLAGS (\\Seen)");
        await h.CommandAsync("s", "SELECT INBOX");
        var keyword = await h.CommandAsync("b", "STORE 1 +FLAGS (Important)");
        var recent = await h.CommandAsync("c", "STORE 1 +FLAGS (\\Recent)");
        var syntax = await h.CommandAsync("d", "STORE 1 TOGGLE (\\Seen)");

        Assert.StartsWith("a NO [READ-ONLY]", readOnly[^1], StringComparison.Ordinal);
        Assert.StartsWith("b NO [CANNOT]", keyword[^1], StringComparison.Ordinal);
        Assert.StartsWith("c NO [CANNOT]", recent[^1], StringComparison.Ordinal);
        Assert.StartsWith("d BAD", syntax[^1], StringComparison.Ordinal);
        await h.FinishAsync();
    }

    [Fact]
    public async Task Expunge_removes_deleted_messages_and_reports_each_with_a_shifting_sequence_number()
    {
        await using var h = new SessionHarness();
        var u1 = h.Read.Add(h.AliceId, Mail1);
        var u2 = h.Read.Add(h.AliceId, Mail2);
        var u3 = h.Read.Add(h.AliceId, Mail1);
        await h.LoginAsync();
        await h.CommandAsync("s", "SELECT INBOX");
        await h.CommandAsync("a", "STORE 1,2 +FLAGS.SILENT (\\Deleted)");

        var expunge = await h.CommandAsync("b", "EXPUNGE");
        var search = await h.CommandAsync("c", "UID SEARCH ALL");

        Assert.Equal(["* 1 EXPUNGE", "* 1 EXPUNGE"], expunge.Where(l => l.EndsWith("EXPUNGE", StringComparison.Ordinal)).ToArray());
        Assert.Contains($"* SEARCH {u3}", search);
        Assert.True(h.Read.IsExpunged(h.AliceId, u1));
        Assert.True(h.Read.IsExpunged(h.AliceId, u2));
        Assert.False(h.Read.IsExpunged(h.AliceId, u3));
        await h.FinishAsync();
    }

    [Fact]
    public async Task Close_expunges_in_a_read_write_folder_and_examine_close_does_not()
    {
        await using var h = new SessionHarness();
        var uid = h.Read.Add(h.AliceId, Mail1);
        await h.LoginAsync();
        await h.CommandAsync("e", "SELECT INBOX");
        await h.CommandAsync("a", "STORE 1 +FLAGS.SILENT (\\Deleted)");
        await h.CommandAsync("b", "CLOSE");

        Assert.True(h.Read.IsExpunged(h.AliceId, uid));

        var uid2 = h.Read.Add(h.AliceId, Mail2);
        await h.CommandAsync("c", "SELECT INBOX");
        await h.CommandAsync("d", "STORE 1 +FLAGS.SILENT (\\Deleted)");
        await h.CommandAsync("e2", "SELECT INBOX");
        await h.CommandAsync("f", "EXAMINE INBOX");
        var expungeReadOnly = await h.CommandAsync("g", "EXPUNGE");
        await h.CommandAsync("h", "CLOSE");

        Assert.StartsWith("g NO [READ-ONLY]", expungeReadOnly[^1], StringComparison.Ordinal);
        Assert.False(h.Read.IsExpunged(h.AliceId, uid2));
        await h.FinishAsync();
    }

    [Fact]
    public async Task Uids_rise_in_arrival_order_and_are_never_reused_after_an_expunge()
    {
        await using var h = new SessionHarness();
        var first = h.Read.Add(h.AliceId, Mail1);
        await h.LoginAsync();
        await h.CommandAsync("s", "SELECT INBOX");
        await h.CommandAsync("a", "STORE 1 +FLAGS.SILENT (\\Deleted)");
        await h.CommandAsync("b", "EXPUNGE");
        var second = h.Read.Add(h.AliceId, Mail2);

        var select = await h.CommandAsync("c", "SELECT INBOX");
        var fetch = await h.CommandAsync("d", "FETCH 1 UID");

        Assert.True(second > first);
        Assert.Contains($"* OK [UIDNEXT {second + 1}] Predicted next UID", select);
        Assert.Contains($"* 1 FETCH (UID {second})", fetch);
        Assert.Contains("* OK [UIDVALIDITY 4242] UIDs valid", select);
        await h.FinishAsync();
    }

    [Fact]
    public async Task Quarantined_messages_are_never_listed_counted_fetched_or_searchable()
    {
        await using var h = new SessionHarness();
        var visible = h.Read.Add(h.AliceId, Mail1);
        var held = h.Read.Add(h.AliceId, "From: x@y.test\r\nSubject: SECRET held\r\n\r\nheld body\r\n", state: "held");
        var reported = h.Read.Add(h.AliceId, "From: x@y.test\r\nSubject: SECRET reported\r\n\r\nreported body\r\n", state: "reported");
        var purged = h.Read.Add(h.AliceId, "From: x@y.test\r\nSubject: SECRET purged\r\n\r\npurged body\r\n", state: "purged");
        await h.LoginAsync();

        var status = await h.CommandAsync("a", "STATUS INBOX (MESSAGES UNSEEN)");
        var select = await h.CommandAsync("b", "SELECT INBOX");
        var fetchAll = await h.CommandAsync("c", "FETCH 1:* (UID BODY.PEEK[])");
        var uidFetch = await h.CommandAsync("d", $"UID FETCH {held},{reported},{purged} (UID BODY.PEEK[])");
        var search = await h.CommandAsync("e", "SEARCH SUBJECT SECRET");
        var searchAll = await h.CommandAsync("f", "UID SEARCH ALL");
        var store = await h.CommandAsync("g", $"UID STORE {held} +FLAGS (\\Deleted)");
        var expunge = await h.CommandAsync("i", "EXPUNGE");

        Assert.Contains("* STATUS INBOX (MESSAGES 1 UNSEEN 1)", status);
        Assert.Contains("* 1 EXISTS", select);
        var everything = string.Join("\n", fetchAll.Concat(uidFetch).Concat(search).Concat(searchAll).Concat(store).Concat(expunge));
        Assert.DoesNotContain("SECRET", everything, StringComparison.Ordinal);
        Assert.DoesNotContain("held body", everything, StringComparison.Ordinal);
        Assert.Contains($"* SEARCH {visible}", searchAll);
        Assert.DoesNotContain(uidFetch, l => l.StartsWith("* ", StringComparison.Ordinal));
        Assert.Equal(MailMarks.None, h.Read.FlagsOf(h.AliceId, held));
        Assert.False(h.Read.IsExpunged(h.AliceId, held));
        await h.FinishAsync();
    }

    [Fact]
    public async Task A_mailbox_sees_only_its_own_mail_and_only_asks_the_store_for_its_own_id()
    {
        await using var h = new SessionHarness();
        h.Read.Add(h.AliceId, Mail1);
        h.Read.Add(h.BobId, "From: x@y.test\r\nSubject: BOBS PRIVATE\r\n\r\nbob body\r\n");
        await h.LoginAsync("alice");

        var select = await h.CommandAsync("a", "SELECT INBOX");
        var fetch = await h.CommandAsync("b", "UID FETCH 1:* (UID BODY.PEEK[])");
        var search = await h.CommandAsync("c", "SEARCH SUBJECT BOBS");
        var bobFolder = await h.CommandAsync("d", "SELECT bob@bazaar.test/INBOX");
        var namespaceTrick = await h.CommandAsync("e", "SELECT \"#user.bob/INBOX\"");
        var list = await h.CommandAsync("f", "LIST \"\" \"*bob*\"");

        Assert.Contains("* 1 EXISTS", select);
        Assert.DoesNotContain("BOBS PRIVATE", string.Join("\n", fetch.Concat(search)), StringComparison.Ordinal);
        Assert.StartsWith("d NO [NONEXISTENT]", bobFolder[^1], StringComparison.Ordinal);
        Assert.StartsWith("e NO [NONEXISTENT]", namespaceTrick[^1], StringComparison.Ordinal);
        Assert.DoesNotContain(list, l => l.StartsWith("* LIST", StringComparison.Ordinal));
        Assert.All(h.Read.Calls, call => Assert.EndsWith(h.AliceId.ToString(), call, StringComparison.Ordinal));
        await h.FinishAsync();
    }

    [Fact]
    public async Task The_sent_folder_lists_only_sent_mail_of_the_mailbox()
    {
        await using var h = new SessionHarness();
        h.Read.Add(h.AliceId, Mail1);
        h.Read.Add(h.AliceId, "From: alice@bazaar.test\r\nSubject: Out\r\n\r\nsent body\r\n", MailFolder.Sent, "sent");
        h.Read.Add(h.AliceId, "From: alice@bazaar.test\r\nSubject: Queued\r\n\r\nqueued body\r\n", MailFolder.Sent, "queued");
        await h.LoginAsync();

        var select = await h.CommandAsync("a", "SELECT Sent");
        var fetch = await h.CommandAsync("b", "FETCH 1:* BODY.PEEK[TEXT]");

        Assert.Contains("* 1 EXISTS", select);
        Assert.Contains("<literal>sent body\r\n", fetch);
        Assert.DoesNotContain("queued body", string.Join("\n", fetch), StringComparison.Ordinal);
        await h.FinishAsync();
    }

    [Theory]
    [InlineData("APPEND INBOX {10}")]
    [InlineData("COPY 1 Sent")]
    [InlineData("MOVE 1 Sent")]
    [InlineData("CREATE Archive")]
    [InlineData("DELETE Sent")]
    [InlineData("RENAME Sent Gone")]
    [InlineData("SUBSCRIBE Sent")]
    [InlineData("UNSUBSCRIBE Sent")]
    [InlineData("UID COPY 1 Sent")]
    [InlineData("NAMESPACE")]
    [InlineData("SORT (DATE) UTF-8 ALL")]
    public async Task Write_commands_and_everything_else_answer_no_with_a_clear_text(string command)
    {
        await using var h = new SessionHarness();
        h.Read.Add(h.AliceId, Mail1);
        await h.LoginAsync();
        await h.CommandAsync("s", "SELECT INBOX");

        var tag = "x";
        await h.Client.SendLineAsync($"{tag} {command}");
        var reply = await h.Client.ReadUntilTaggedAsync(tag, 3000);

        Assert.StartsWith("x NO", reply[^1], StringComparison.Ordinal);
        Assert.Contains("[CANNOT]", reply[^1], StringComparison.Ordinal);
        Assert.DoesNotContain(h.Read.Calls, c => !c.StartsWith("GetStatus", StringComparison.Ordinal) && !c.StartsWith("List", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_command_in_the_wrong_state_is_bad()
    {
        await using var h = new SessionHarness();
        await h.LoginAsync();

        var fetch = await h.CommandAsync("a", "FETCH 1 FLAGS");
        var expunge = await h.CommandAsync("b", "EXPUNGE");
        var relogin = await h.CommandAsync("c", "LOGIN a b");

        Assert.StartsWith("a BAD", fetch[^1], StringComparison.Ordinal);
        Assert.StartsWith("b BAD", expunge[^1], StringComparison.Ordinal);
        Assert.StartsWith("c BAD", relogin[^1], StringComparison.Ordinal);
        await h.FinishAsync();
    }

    [Fact]
    public async Task A_store_failure_answers_a_temporary_failure_and_keeps_the_session()
    {
        await using var h = new SessionHarness();
        h.Read.Add(h.AliceId, Mail1);
        await h.LoginAsync();
        h.Read.Throws = true;

        var select = await h.CommandAsync("a", "SELECT INBOX");
        h.Read.Throws = false;
        var again = await h.CommandAsync("b", "SELECT INBOX");

        Assert.StartsWith("a NO [UNAVAILABLE] Temporary failure", select[^1], StringComparison.Ordinal);
        Assert.DoesNotContain(select, l => l.Contains("store down", StringComparison.Ordinal));
        Assert.StartsWith("b OK", again[^1], StringComparison.Ordinal);
        await h.FinishAsync();
    }

    [Fact]
    public async Task Noop_reports_mail_that_arrived_and_messages_expunged_elsewhere()
    {
        await using var h = new SessionHarness();
        var first = h.Read.Add(h.AliceId, Mail1);
        await h.LoginAsync();
        await h.CommandAsync("s", "SELECT INBOX");
        h.Read.Add(h.AliceId, Mail2);

        var arrived = await h.CommandAsync("a", "NOOP");

        Assert.Contains("* 2 EXISTS", arrived);

        await h.Read.UpdateFlagsAsync(h.AliceId, MailFolder.Inbox, first, MailMarks.Deleted | MailMarks.Seen, MailMarks.None, CancellationToken.None);
        await h.Read.ExpungeAsync(h.AliceId, MailFolder.Inbox, CancellationToken.None);
        var gone = await h.CommandAsync("b", "NOOP");

        Assert.Contains("* 1 EXPUNGE", gone);
        await h.FinishAsync();
    }

    [Fact]
    public async Task Idle_pushes_new_mail_and_ends_on_done()
    {
        await using var h = new SessionHarness(ImapListenerOptions.Create(IPAddress.Loopback, 0, idlePoll: TimeSpan.FromMilliseconds(100)));
        h.Read.Add(h.AliceId, Mail1);
        await h.LoginAsync();
        await h.CommandAsync("s", "SELECT INBOX");

        await h.Client.SendLineAsync("a IDLE");
        Assert.Equal("+ idling", await h.Client.ReadLineAsync());
        h.Read.Add(h.AliceId, Mail2);
        Assert.Equal("* 2 EXISTS", await h.Client.ReadLineAsync());
        await h.Client.SendLineAsync("DONE");
        var done = await h.Client.ReadUntilTaggedAsync("a");

        Assert.StartsWith("a OK", done[^1], StringComparison.Ordinal);
        var after = await h.CommandAsync("b", "NOOP");
        Assert.StartsWith("b OK", after[^1], StringComparison.Ordinal);
        await h.FinishAsync();
    }

    [Fact]
    public async Task Idle_has_a_hard_cap_and_then_the_connection_closes()
    {
        await using var h = new SessionHarness(ImapListenerOptions.Create(IPAddress.Loopback, 0, idleMax: TimeSpan.FromMilliseconds(400), idlePoll: TimeSpan.FromMilliseconds(100)));
        await h.LoginAsync();

        await h.Client.SendLineAsync("a IDLE");
        Assert.Equal("+ idling", await h.Client.ReadLineAsync());

        Assert.Equal("* BYE IDLE time limit reached", await h.Client.ReadLineAsync());
        Assert.True(await h.Client.IsClosedAsync());
        await h.Run.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Something_other_than_done_during_idle_is_bad()
    {
        await using var h = new SessionHarness();
        await h.LoginAsync();

        await h.Client.SendLineAsync("a IDLE");
        await h.Client.ReadLineAsync();
        await h.Client.SendLineAsync("FETCH 1 FLAGS");
        var reply = await h.Client.ReadUntilTaggedAsync("a");

        Assert.StartsWith("a BAD", reply[^1], StringComparison.Ordinal);
        await h.FinishAsync();
    }

    [Fact]
    public async Task The_session_has_a_hard_time_limit()
    {
        await using var h = new SessionHarness(ImapListenerOptions.Create(IPAddress.Loopback, 0, maxSession: TimeSpan.FromMilliseconds(400)));
        await h.StartAsync();

        Assert.Equal("* BYE Session time limit reached", await h.Client.ReadLineAsync());
        Assert.True(await h.Client.IsClosedAsync());
        await h.Run.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task A_quiet_client_is_dropped_at_the_idle_cap()
    {
        await using var h = new SessionHarness(ImapListenerOptions.Create(IPAddress.Loopback, 0, idleCap: TimeSpan.FromMilliseconds(300)));
        await h.StartAsync();

        Assert.Equal("* BYE Timeout", await h.Client.ReadLineAsync());
        await h.Run.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Logout_says_bye_and_closes()
    {
        await using var h = new SessionHarness();
        await h.LoginAsync();

        var reply = await h.CommandAsync("a", "LOGOUT");

        Assert.Contains("* BYE Logging out", reply);
        Assert.StartsWith("a OK", reply[^1], StringComparison.Ordinal);
        await h.Run.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task A_hundred_failed_commands_close_the_connection()
    {
        await using var h = new SessionHarness();
        await h.LoginAsync();

        List<string> last = [];
        for (var i = 1; i <= BuiltInMailFloors.ImapMaxFailedCommands; i++)
        {
            last = await h.CommandAsync("f" + i, "FROBNICATE");
        }

        Assert.Contains("* BYE Too many failed commands", last);
        Assert.True(await h.Client.IsClosedAsync());
        await h.Run.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Imap_listener_options_never_loosen_a_floor()
    {
        var wide = ImapListenerOptions.Create(
            IPAddress.Loopback, 993,
            authFailuresPerIpPerHour: 1000, connectionsPerIp: 1000, globalConnections: 100000,
            maxSession: TimeSpan.FromDays(1), idleCap: TimeSpan.FromDays(1), idleMax: TimeSpan.FromDays(1),
            writeTimeout: TimeSpan.FromDays(1), partialCommandWait: TimeSpan.FromDays(1), maxFetchMessages: 1_000_000, maxFailedCommands: 100000);
        var zero = ImapListenerOptions.Create(IPAddress.Loopback, 993, 0, -1, 0, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, null, 0, 0);

        foreach (var o in new[] { wide, zero })
        {
            Assert.Equal(8192, o.MaxLineBytes);
            Assert.Equal(4096, o.MaxLiteralBytes);
            Assert.Equal(100, o.MaxFailedCommands);
            Assert.Equal(5, o.MaxFailedAuthPerConnection);
            Assert.Equal(10, o.AuthFailuresPerIpPerHour);
            Assert.Equal(10, o.ConnectionsPerIp);
            Assert.Equal(200, o.GlobalConnections);
            Assert.Equal(TimeSpan.FromMinutes(30), o.MaxSession);
            Assert.Equal(TimeSpan.FromMinutes(29), o.IdleCap);
            Assert.Equal(TimeSpan.FromMinutes(30), o.IdleMax);
            Assert.Equal(TimeSpan.FromSeconds(60), o.WriteTimeout);
            Assert.Equal(5000, o.MaxFetchMessages);
            Assert.Equal(50, o.MaxFetchBodies);
        }

        var strict = ImapListenerOptions.Create(IPAddress.Loopback, 993, 3, 2, 5, TimeSpan.FromMinutes(5), maxFetchMessages: 10);
        Assert.Equal(3, strict.AuthFailuresPerIpPerHour);
        Assert.Equal(2, strict.ConnectionsPerIp);
        Assert.Equal(TimeSpan.FromMinutes(5), strict.MaxSession);
        Assert.Equal(10, strict.MaxFetchMessages);
        Assert.Equal(10, strict.MaxFetchBodies);
        Assert.Throws<ArgumentOutOfRangeException>(() => ImapListenerOptions.Create(IPAddress.Loopback, 70000));
    }
}
