using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Endpoints;
using PersonalDashboard.Api.WorkBrief;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public class WorkBriefFeedbackTests
{
    private static AppDbContext CreateDb() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    [Fact]
    public async Task Generation_receives_standing_preferences_and_only_the_current_days_corrections()
    {
        await using var db = CreateDb();
        var today = WorkBriefGenerator.Today;
        var yesterday = today.AddDays(-1);
        await WorkBriefEndpoints.SaveNote(null, new("once", "item", "wb_old", "Already handled", yesterday), db, default);
        await WorkBriefEndpoints.SaveNote(null, new("ongoing", "assistant", null, "Put deadlines first", yesterday), db, default);
        await WorkBriefEndpoints.SaveNote(null, new("once", "item", "wb_current", "Waiting on them", today), db, default);
        var notes = await WorkBriefEndpoints.ActiveFeedback(db, today).ToListAsync();
        Assert.Equal(["Put deadlines first", "Waiting on them"], notes.Select(n => n.Text));
        var standing = await db.WorkBriefNotes.SingleAsync(n => n.Scope == "ongoing");
        await WorkBriefEndpoints.SaveNote(standing.Id, new("ongoing", "brief", null, "Prefer blockers", null), db, default);
        Assert.DoesNotContain(await WorkBriefEndpoints.ActiveFeedback(db, today).ToListAsync(), n => n.Text == "Put deadlines first");
        Assert.Equal(yesterday, standing.Day);
    }

    [Theory]
    [InlineData("once", "assistant", null, "A note")]
    [InlineData("ongoing", "item", null, "A note")]
    [InlineData("ongoing", "item", "invalid key", "A note")]
    [InlineData("forever", "brief", null, "A note")]
    [InlineData("once", "brief", null, "  ")]
    public async Task Invalid_feedback_is_refused(string scope, string target, string? key, string text)
    {
        await using var db = CreateDb();
        var result = await WorkBriefEndpoints.SaveNote(null, new(scope, target, key, text, null), db, default);
        Assert.Equal(400, ((IStatusCodeHttpResult)result).StatusCode);
        Assert.Empty(db.WorkBriefNotes);
    }

    [Fact]
    public void Data_export_includes_notes_but_excludes_oauth_credentials()
    {
        using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql().Options);
        var tables = ExportEndpoints.ExportTables(db);
        Assert.Contains("WorkBriefNotes", tables);
        Assert.DoesNotContain("WorkBriefConnections", tables);
        Assert.DoesNotContain("WorkBriefNotes", ExportEndpoints.ExportTables(db, includeWorkNotes: false));
    }
}
