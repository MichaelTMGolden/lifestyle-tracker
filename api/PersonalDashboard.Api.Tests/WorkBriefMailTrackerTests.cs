using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using PersonalDashboard.Api.WorkBrief;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public class WorkBriefMailTrackerTests
{
    [Fact]
    public async Task Correlates_notification_subject_and_unquoted_links_across_mime_alternatives()
    {
        var plain = Part("text/plain", "Please review the change.");
        var html = Part("text/html", """
            <p>Please review <a href="https://github.com/acme/app/pull/42?token=private#comment">the change</a>.</p>
            <a title="ignore href='https://github.com/acme/excluded/pull/1'" href="https://acme.atlassian.net/browse/APP-71#updates">Jira</a>
            <a data-href="https://github.com/acme/excluded/issues/2">Next</a>
            <a href="https://example.test/redirect?go=https://github.com/acme/excluded/issues/3">More</a>
            <div>---------- Forwarded message ---------</div>
            <a href="https://github.com/acme/excluded/pull/4">Older message</a>
            """);
        var attachment = Part("text/html", """<a href="https://github.com/acme/excluded/pull/5">Attachment</a>""", "old.html");
        var evidence = await Mail("Re: [acme/other] Add settings (PR #91)", [plain, html, attachment]);

        Assert.Equal(3, evidence.TrackerHints.Split('\n').Length);
        Assert.Contains("https://github.com/acme/app/pull/42", evidence.TrackerHints);
        Assert.Contains("https://acme.atlassian.net/browse/APP-71", evidence.TrackerHints);
        Assert.Contains("https://github.com/acme/other/pull/91", evidence.TrackerHints);
        Assert.DoesNotContain("private", evidence.TrackerHints);
        var promptContext = JsonSerializer.Serialize(evidence);
        Assert.Contains("Please review the change.", promptContext);
        Assert.DoesNotContain("github.com", promptContext);
        Assert.DoesNotContain("APP-71", promptContext);
        Assert.DoesNotContain("TrackerHints", promptContext);
    }

    [Fact]
    public async Task Ignores_quoted_plain_text_and_html_and_ambiguous_subject_numbers()
    {
        var evidence = await Mail("[acme/app] Catch up (#123)", [
            Part("text/plain", "Sounds good.\nOn Friday the team wrote:\nhttps://github.com/acme/excluded/issues/6"),
            Part("text/html", """<p>Sounds good.</p><blockquote><a href="https://acme.atlassian.net/browse/APP-99">Request</a></blockquote>""")
        ]);
        Assert.Empty(evidence.TrackerHints);
    }

    private static object Part(string type, string text, string filename = "") => new {
        mimeType = type, filename, body = new { data = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(text)) }
    };

    private static async Task<BriefEvidence> Mail(string subject, object[] parts)
    {
        var thread = new { messages = new[] { new {
            internalDate = "1720000000000", labelIds = new[] { "INBOX" },
            payload = new { mimeType = "multipart/alternative", parts, headers = new[] { new { name = "Subject", value = subject } } }
        } } };
        using var http = new HttpClient(new MailHandler(thread));
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["WORK_GMAIL_ACCOUNT"] = "owner@example.test"
        }).Build();
        return Assert.Single(await new WorkBriefSources(http, config).GmailAsync("token", DateTimeOffset.UtcNow, [], default));
    }

    private sealed class MailHandler(object thread) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("gmail.googleapis.com", request.RequestUri!.Host);
            object body = request.RequestUri.AbsolutePath.EndsWith("/threads")
                ? new { threads = new[] { new { id = "abc" } } } : thread;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(body) });
        }
    }
}
