using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using PersonalDashboard.Api.PersonalInbox;
using PersonalDashboard.Api.WorkBrief;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public sealed class GmailInboxTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 11, 0, 0, TimeSpan.Zero);

    private sealed record Message(string Id, string Subject = "Winter sale", int Days = 45,
        string From = "news@example.test", string? Flag = null, bool List = true, bool Reply = false, string Version = "13")
    {
        public object Detail()
        {
            var headers = new List<object> { new { name = "From", value = From }, new { name = "Subject", value = Subject } };
            if (List) headers.Add(new { name = "List-Unsubscribe", value = "<https://unsafe.test/never-follow>" });
            if (Reply) headers.Add(new { name = "In-Reply-To", value = "conversation@example.test" });
            var labels = new List<string> { "INBOX", "CATEGORY_PROMOTIONS" };
            if (Flag == "ARCHIVED") labels.Remove("INBOX");
            else if (Flag == "UNREAD_IMPORTANT") labels.AddRange(["UNREAD", "IMPORTANT"]);
            else if (Flag != null) labels.Add(Flag);
            return new { id = Id, threadId = Id + "ab", historyId = Version, labelIds = labels,
                internalDate = Now.AddDays(-Days).ToUnixTimeMilliseconds().ToString(), payload = new { headers } };
        }
    }

    private sealed class Fixture(params Message[] messages) : HttpMessageHandler, IHttpClientFactory, IWorkTokenSource
    {
        public string Profile = "home@example.test";
        public string? Page;
        public int PagesRead;
        public string? Query;
        public string? FailWrite;
        public readonly List<string> Writes = [];
        public readonly Dictionary<string, Message> Mail = messages.ToDictionary(m => m.Id);
        public GmailInbox Inbox(string expectedAccount = "home@example.test") => new(this, this,
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
                ["PERSONAL_GOOGLE_ACCOUNT"] = expectedAccount, ["WORK_GMAIL_ACCOUNT"] = "work@example.test"
            }).Build());

        public Task<string> GetAccessTokenAsync(string source, CancellationToken ct)
        {
            Assert.Equal("personal-gmail", source);
            return Task.FromResult("personal-token");
        }

        public HttpClient CreateClient(string name)
        {
            Assert.Equal("WorkBriefHttp", name);
            return new(this, false);
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("Bearer personal-token", request.Headers.Authorization?.ToString());
            var uri = request.RequestUri!;
            Assert.Equal("https://gmail.googleapis.com", uri.GetLeftPart(UriPartial.Authority));
            const string root = "/gmail/v1/users/me/";
            Assert.StartsWith(root, uri.AbsolutePath);
            var path = uri.AbsolutePath[root.Length..];
            var query = QueryHelpers.ParseQuery(uri.Query);
            if (path == "profile") return Ok(new { emailAddress = Profile });
            if (path == "messages")
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal("30", query["maxResults"].ToString());
                Query = query["q"];
                PagesRead++;
                if (PagesRead > 1 && Page != null) Assert.Equal(Page, query["pageToken"].ToString());
                var skip = query.ContainsKey("pageToken") ? 30 : 0;
                return Ok(new { messages = Mail.Keys.Skip(skip).Take(30).Select(id => new { id }), nextPageToken = Page });
            }
            var parts = path.Split('/');
            Assert.Equal("messages", parts[0]);
            string id = parts[1];
            if (!Mail.TryGetValue(id, out var item)) return new(HttpStatusCode.NotFound);
            if (request.Method == HttpMethod.Get)
            {
                Assert.Equal(2, parts.Length);
                Assert.Equal("metadata", query["format"].ToString());
                Assert.Contains("List-Unsubscribe", query["metadataHeaders"].ToArray());
                Assert.DoesNotContain("body", query["fields"].ToString());
                Assert.DoesNotContain("snippet", query["fields"].ToString());
                return Ok(item.Detail());
            }
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("modify", parts[2]);
            var payload = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
            var property = Assert.Single(payload.EnumerateObject());
            Assert.Equal("removeLabelIds", property.Name);
            Assert.Equal("INBOX", Assert.Single(property.Value.EnumerateArray()).GetString());
            Writes.Add(id);
            if (FailWrite == id) return new(HttpStatusCode.ServiceUnavailable);
            Mail[id] = item with { Flag = "ARCHIVED", Version = "14" };
            return Ok(new { id, labelIds = new[] { "CATEGORY_PROMOTIONS" } });
        }

        private static HttpResponseMessage Ok(object response) => new(HttpStatusCode.OK) { Content = JsonContent.Create(response) };
    }

    [Fact]
    public async Task Cleanup_only_previews_old_read_mailing_list_promotions()
    {
        using var source = new Fixture(new("a"), new("b", Flag: "IMPORTANT"), new("c", Flag: "STARRED"),
            new("d", Flag: "CATEGORY_PERSONAL"), new("e", Flag: "UNREAD"), new("f", Flag: "Label_4"),
            new("11", List: false), new("12", Reply: true), new("13", Days: 30), new("14", Version: ""),
            new("15", Flag: "ARCHIVED"), new("16", Subject: "Re: Quick question"));
        var result = await source.Inbox().ReviewAsync("cleanup", 30, Now, default);
        Assert.Equal("a", Assert.Single(result.Items).Id);
        Assert.Equal(12, result.Checked);
        Assert.Contains("in:inbox category:promotions is:read", source.Query);
        Assert.Contains("-has:attachment", source.Query);
        Assert.Contains($"before:{Now.AddDays(-30).ToUnixTimeSeconds()}", source.Query);
        Assert.Empty(source.Writes);
    }

    [Theory]
    [InlineData("Your receipt for yesterday")]
    [InlineData("Booking confirmation")]
    [InlineData("Security alert")]
    [InlineData("Lab results available")]
    [InlineData("Your appointment has changed")]
    [InlineData("Your policy renewal")]
    [InlineData("Invoice attached")]
    [InlineData("=?UTF-8?B?SW52b2ljZQ==?=")]
    public async Task Keeps_transactional_sensitive_and_ambiguous_subjects(string subject)
    {
        using var source = new Fixture(new Message("a", subject));
        Assert.Empty((await source.Inbox().ReviewAsync("cleanup", 30, Now, default)).Items);
    }

    [Fact]
    public async Task Unread_important_and_repeated_list_senders_have_distinct_read_only_results()
    {
        using var source = new Fixture(new("1", Days: 3, Flag: "UNREAD_IMPORTANT", List: false),
            new("2", Days: 2), new("3", Days: 1), new("4", Days: 1, From: "other@example.test"), new("5", Days: 35));
        var inbox = source.Inbox();
        var important = Assert.Single((await inbox.ReviewAsync("important", 30, Now, default)).Items);
        Assert.Equal("1", important.Id);
        Assert.Equal("https://mail.google.com/mail/u/?authuser=home%40example.test#all/1ab", important.Url);
        Assert.Contains("is:unread", source.Query);
        var subscription = Assert.Single((await inbox.ReviewAsync("subscriptions", 30, Now, default)).Items);
        Assert.Contains("category:promotions", source.Query);
        Assert.Equal(2, subscription.Count);
        Assert.Equal(Now.AddDays(-1), subscription.ReceivedAt);
        Assert.Equal("news@example.test", subscription.Sender);
        Assert.Empty(subscription.Subject);
        Assert.Empty(source.Writes);
    }

    [Fact]
    public async Task Preview_reports_omitted_matches_and_unavailable_messages()
    {
        using var source = new Fixture(Enumerable.Range(1, 21).Select(n => new Message(n.ToString())).ToArray()) { Page = "more" };
        source.Mail.Add("invalid-id", new("invalid-id"));
        var result = await source.Inbox().ReviewAsync("cleanup", 30, Now, default);
        Assert.True(result.More);
        Assert.Equal(GmailInbox.PreviewLimit, result.Items.Count);
        Assert.Equal(1, result.Unavailable);
        Assert.Equal(1, source.PagesRead);
    }

    [Fact]
    public async Task Cleanup_reaches_past_a_protected_first_page_and_stays_bounded()
    {
        using var source = new Fixture(Enumerable.Range(1, 64).Select(n => new Message(n.ToString(), List: n == 31)).ToArray())
            { Page = "a+/=" };
        var result = await source.Inbox().ReviewAsync("cleanup", 30, Now, default);
        Assert.Equal("31", Assert.Single(result.Items).Id);
        Assert.True(result.More);
        Assert.Equal(60, result.Checked);
        Assert.Equal(2, source.PagesRead);
    }

    [Fact]
    public async Task Archive_rechecks_profile_and_every_selected_message_even_on_retry()
    {
        using var source = new Fixture(new("a"), new("b"), new("c"), new("d"), new("e"), new("f"));
        var inbox = source.Inbox();
        var preview = await inbox.ReviewAsync("cleanup", 30, Now, default);
        var targets = preview.Items.Where(x => x.Id != "f").Select(x => new ArchiveTarget(x.Id, x.Stamp)).ToList();
        source.Mail["b"] = new("b", Flag: "STARRED");
        source.Mail["c"] = new("c", Version: "14");
        source.Mail.Remove("d");
        source.FailWrite = "e";

        source.Profile = "work@example.test";
        Assert.Equal(409, (await Assert.ThrowsAsync<WorkConnectionException>(() =>
            inbox.ArchiveAsync(targets, 30, Now, default))).StatusCode);
        Assert.Empty(source.Writes);
        source.Profile = "home@example.test";
        Assert.Equal(new ArchiveResult(1, 3, 1), await inbox.ArchiveAsync(targets, 30, Now, default));
        Assert.Equal(["a", "e"], source.Writes);
        source.FailWrite = null;
        source.Mail["a"] = new("a", Version: "15"); // Owner moved it back into the inbox.
        Assert.Equal(new ArchiveResult(1, 4, 0), await inbox.ArchiveAsync(targets, 30, Now, default));
        Assert.Equal(["a", "e", "e"], source.Writes);
    }

    [Fact]
    public async Task Rejects_an_old_preview_against_a_different_personal_account()
    {
        using var source = new Fixture(new Message("a"));
        var original = Assert.Single((await source.Inbox().ReviewAsync("cleanup", 30, Now, default)).Items);
        source.Profile = "other@example.test";
        var changed = source.Inbox(source.Profile);
        var targets = new[] { new ArchiveTarget("a", original.Stamp) };
        Assert.Equal(new ArchiveResult(0, 1, 0), await changed.ArchiveAsync(targets, 30, Now, default));
        Assert.Empty(source.Writes);
    }
}
