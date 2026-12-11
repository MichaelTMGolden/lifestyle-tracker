using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using PersonalDashboard.Api.WorkBrief;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public sealed class GmailQuestionHistoryTests
{
    private const string Owner = "michael@example.test";
    private const string Ana = "Ana <ana@example.test>";
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);
    private static readonly IConfiguration Config = new ConfigurationBuilder().AddInMemoryCollection(
        new Dictionary<string, string?> { ["WORK_GMAIL_ACCOUNT"] = Owner }).Build();

    [Fact]
    public async Task Discovery_reaches_archived_mail_and_uses_message_identity_even_outside_last_six_turns()
    {
        var asked = Mail("a1", -60, Ana, Owner, "Can you send a revised design?");
        var second = Mail("a2", -59, Ana, Owner, "Which launch date works?");
        var ambient = Enumerable.Range(1, 8).Select(i => Mail($"b{i}", -50 + i, "other@example.test", "team@example.test", "For information."));
        using var http = Client(r => {
            if (r.AbsolutePath.EndsWith("/threads"))
            {
                var args = QueryHelpers.ParseQuery(r.Query);
                var search = args["q"].ToString();
                if (args["maxResults"] == "8")
                {
                    Assert.Contains("{to:me cc:me}", search);
                    Assert.DoesNotContain("in:inbox", search);
                    Assert.DoesNotContain("is:unread", search);
                }
                return Json(new { threads = new[] { new { id = "abc" } } });
            }
            return Json(new { messages = new[] { asked, second }.Concat(ambient)
                .Append(Mail("c1", -30, Ana, Owner, "Can you send a new draft?")) });
        });
        var sources = new WorkBriefSources(http, Config);
        var history = await sources.GmailQuestionsAsync("test", Request(), default);
        Assert.Empty(history.Warnings);
        Assert.Equal(3, history.Evidence.DistinctBy(e => e.Key).Count());
        var entries = history.Evidence.Select(e => Assert.Single(e.DirectStatements)).ToArray();
        Assert.All(entries, e => Assert.Equal("abc", e.Pointer!.ConversationId));
        Assert.Contains(entries, e => e.Pointer!.MessageId == "a1" && e.Key == BriefEvidence.KeyFor("Gmail statement", "abc:a1"));
        Assert.DoesNotContain(history.Evidence, e => e.Excerpt.Contains("For information"));
        var recent = await sources.GmailAsync("test", Now.AddDays(-7), [], default);
        Assert.DoesNotContain(recent.SelectMany(e => e.DirectStatements), s => s.Pointer?.MessageId == "a1");
        var shared = Assert.Single(recent.SelectMany(e => e.DirectStatements), s => s.Pointer?.MessageId == "c1");
        Assert.Contains(entries, e => e.Key == shared.Key && e.Pointer == shared.Pointer);
    }

    [Fact]
    public async Task Metadata_recheck_only_closes_a_real_later_sent_reply_to_that_asker()
    {
        var asked = Mail("a1", -110, Ana, Owner, "Can you send the mockup?");
        var reasked = Mail("a2", -4, Ana, Owner, "Could you send a second revision?");
        var separate = Mail("b1", -90, "Ben <ben@example.test>", Owner, "When is the release?");
        var aliased = Mail("alias", -89, "publisher@example.test", Owner, "Which option should we use?");
        var messages = new[] { asked, separate, aliased, Mail("d", -80, Owner, "ben@example.test", "yes", ["SENT", "DRAFT"]),
            Mail("r", -70, Owner, "ben@example.test", "Out of office", ["SENT"], automated: true),
            Mail("f", -60, Owner, "other@example.test", "Forwarding their note", ["SENT"]),
            Mail("s", -50, Owner, "ana@example.test", "Yes", ["SENT"]),
            Mail("t", -45, Owner, "feedback@example.test", "The first option", ["SENT"], replyToId: "alias"), reasked };
        int detailReads = 0;
        using var http = Client(r => {
            if (r.AbsolutePath.EndsWith("/threads")) return Json(new { });
            Assert.Equal("/gmail/v1/users/me/threads/abc", r.AbsolutePath);
            Assert.Equal("metadata", QueryHelpers.ParseQuery(r.Query)["format"]);
            detailReads++;
            return Json(new { messages });
        });
        var watches = new[] { Watch("a1", -110), Watch("b1", -90), Watch("alias", -89), Watch("a2", -4) };
        var read = await new WorkBriefSources(http, Config).GmailQuestionsAsync("test", Request(watches: watches), default);
        Assert.Equal(new[] { "key-a1", "key-alias" }, read.AnsweredKeys.Order());
        Assert.Empty(read.Evidence);
        Assert.Empty(read.Warnings);
        Assert.Equal(1, detailReads);
    }

    [Fact]
    public async Task Discovery_drops_a_withdrawn_ask_and_includes_later_context_for_other_asks()
    {
        var messages = new[] {
            Mail("1", -70, Ana, Owner, "Can you send a design?"),
            Mail("2", -69, Ana, Owner, "Which option should go first?"),
            Mail("3", -68, Ana, Owner, "Please disregard my earlier question.", replyToId: "1"),
            Mail("4", -67, "ben@example.test", Owner, "When is the cutoff?"),
            Mail("5", -6, "ben@example.test", Owner, "Never mind, I found the answer.")
        };
        using var http = Client(r => r.AbsolutePath.EndsWith("/threads")
            ? Json(new { threads = new[] { new { id = "abc" } } }) : Json(new { messages }));
        var history = await new WorkBriefSources(http, Config).GmailQuestionsAsync("test", Request(), default);
        var candidate = Assert.Single(history.Evidence);
        Assert.Equal("2", Assert.Single(candidate.DirectStatements).Pointer!.MessageId);
        Assert.Contains("Later from Ana:", candidate.Excerpt);
    }

    [Fact]
    public async Task A_busy_thread_resumes_remaining_questions_between_refreshes_without_relying_on_array_offsets()
    {
        int lists = 0;
        var messages = Enumerable.Range(1, 13).Select(i =>
            Mail(i.ToString(), -10 - i, $"person{i}@example.test", Owner, $"Can you draft design {i}?")).ToList();
        using var http = Client(r => {
            if (!r.AbsolutePath.EndsWith("/threads")) return Json(new { messages });
            lists++;
            return Json(new { threads = new[] { new { id = "abc" } } });
        });
        var source = new WorkBriefSources(http, Config);
        var first = await source.GmailQuestionsAsync("test", Request(), default);
        Assert.Equal(8, first.Evidence.Count);
        messages.Add(Mail("sent", 0, Owner, "person3@example.test", "Here it is.", ["SENT"]));
        var rest = await source.GmailQuestionsAsync("test", Request(first.Cursor), default);
        Assert.Equal(5, rest.Evidence.Count);
        Assert.Equal(13, first.Evidence.Concat(rest.Evidence).DistinctBy(e => e.Key).Count());
        Assert.Equal(1, lists);
    }

    [Fact]
    public async Task Failed_page_retries_frozen_bounds_then_moves_to_recent_gap_and_missing_threads_remain_open()
    {
        var pages = new List<(string? Page, string Query)>();
        bool fail = true;
        using var http = Client(r => {
            if (r.AbsolutePath.EndsWith("/threads"))
            {
                var args = QueryHelpers.ParseQuery(r.Query);
                var page = args.GetValueOrDefault("pageToken").FirstOrDefault();
                pages.Add((page, args["q"].ToString()));
                if (page == null) return Json(new { threads = new[] { new { id = "aaa" } }, nextPageToken = "p+2" });
                Assert.Equal("p+2", page);
                return Json(new { threads = new[] { new { id = "bbb" } } });
            }
            if (r.AbsolutePath.EndsWith("/bbb") && fail) return new(HttpStatusCode.ServiceUnavailable);
            if (r.AbsolutePath.EndsWith("/abc")) return new(HttpStatusCode.NotFound);
            return Json(new { messages = Array.Empty<object>() });
        });
        var source = new WorkBriefSources(http, Config);
        var first = await source.GmailQuestionsAsync("test", Request(), default);
        var follow = Request(first.Cursor, [Watch("lost", -99)], Now.AddDays(1));
        var partial = await source.GmailQuestionsAsync("test", follow, default);
        Assert.Equal(first.Cursor, partial.Cursor);
        Assert.Empty(partial.AnsweredKeys);
        Assert.Contains(partial.Warnings, w => w.Contains("remain open"));
        Assert.Contains(partial.Warnings, w => w.Contains("retried"));
        fail = false;
        var fixedPage = await source.GmailQuestionsAsync("test", follow, default);
        Assert.NotEqual(first.Cursor, fixedPage.Cursor);
        _ = await source.GmailQuestionsAsync("test", Request(fixedPage.Cursor, now: Now.AddDays(2)), default);
        Assert.Equal(new string?[] { null, "p+2", "p+2", null }, pages.Select(p => p.Page));
        Assert.Equal(pages[0].Query, pages[2].Query);
        Assert.Contains($"after:{Now.AddDays(-7).ToUnixTimeSeconds() - 1}", pages[3].Query);
    }

    private static QuestionWatch Watch(string id, int day) =>
        new($"key-{id}", new("Gmail", "abc", id, Now.AddDays(day).ToUnixTimeMilliseconds()));
    private static QuestionHistoryRequest Request(string? cursor = null, QuestionWatch[]? watches = null, DateTimeOffset? now = null) =>
        new(now ?? Now, (now ?? Now).AddDays(-90), cursor, watches ?? []);
    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
    private static HttpClient Client(Func<Uri, HttpResponseMessage> respond) => new(new Handler(respond));
    private sealed class Handler(Func<Uri, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct) =>
            Task.FromResult(respond(req.RequestUri!));
    }
    private static object Mail(string id, int day, string from, string to, string text, string[]? labels = null,
        bool automated = false, string? replyToId = null) => new {
        id, internalDate = Now.AddDays(day).ToUnixTimeMilliseconds().ToString(), labelIds = labels ?? [], snippet = text,
        payload = new { mimeType = "text/plain", headers = new[] {
            new { name = "Subject", value = "Design schedule" }, new { name = "From", value = from }, new { name = "To", value = to },
            new { name = "Auto-Submitted", value = automated ? "auto-replied" : "no" },
            new { name = "Message-ID", value = $"<{id}@example.test>" },
            new { name = "In-Reply-To", value = replyToId == null ? "" : $"<{replyToId}@example.test>" }
        } }
    };
}
