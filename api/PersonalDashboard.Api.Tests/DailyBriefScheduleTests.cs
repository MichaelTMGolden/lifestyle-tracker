using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.WorkBrief;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public class DailyBriefScheduleTests
{
    [Theory]
    [InlineData("2026-12-12T07:59:00Z", "2026-12-12T08:00:00Z")] // Saturday
    [InlineData("2026-12-12T08:00:00Z", "2026-12-13T08:00:00Z")]
    [InlineData("2026-03-28T08:00:00Z", "2026-03-29T07:00:00Z")] // Spring clock change
    [InlineData("2026-10-24T08:00:00Z", "2026-10-25T08:00:00Z")] // Autumn clock change
    public void Next_run_is_eight_in_Dublin_every_day(string utc, string next)
    {
        Assert.Equal(DateTimeOffset.Parse(next), DailyBriefSchedule.NextMorning(DateTimeOffset.Parse(utc)));
    }

    [Fact]
    public void Catchup_only_accepts_a_saved_brief_for_today_from_eight_or_later()
    {
        var now = DateTimeOffset.Parse("2026-06-07T10:00:00Z");
        var day = new DateOnly(2026, 6, 7);
        var brief = new WorkBriefResult(day, null, [], [], []) {
            RefreshedAt = DateTimeOffset.Parse("2026-06-07T07:00:00Z")
        };
        Assert.True(DailyBriefSchedule.MorningCovered(now, brief));
        Assert.False(DailyBriefSchedule.MorningCovered(now, brief with { RefreshedAt = brief.RefreshedAt!.Value.AddSeconds(-1) }));
        Assert.False(DailyBriefSchedule.MorningCovered(now, brief with { Day = day.AddDays(-1) }));
    }

    [Fact]
    public async Task Personal_brief_survives_work_failure_and_restart_and_is_removed_on_disconnect()
    {
        var database = Guid.NewGuid().ToString();
        using var services = new ServiceCollection()
            .AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(database)).AddHttpClient().BuildServiceProvider();
        var config = new ConfigurationBuilder().AddInMemoryCollection().Build();
        var clients = services.GetRequiredService<IHttpClientFactory>();
        var work = new WorkConnections(services.GetRequiredService<IServiceScopeFactory>(), config, clients);
        var generator = new WorkBriefGenerator(work, clients, config);
        var day = WorkBriefGenerator.Today;
        using (var scope = services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.TodoItems.Add(new TodoItem { Title = "collect the bike", PlannedFor = day });
            await db.SaveChangesAsync();
            var refresh = new DailyBriefRefresh(db, generator, config, new Lifetime(), clients);
            Assert.Null(await refresh.LatestAsync(default));
            var brief = await refresh.RefreshAsync(false, default);
            Assert.Null(brief.WorkRefreshedAt);
            Assert.Contains(brief.Warnings, w => w.Contains("Work could not be refreshed"));
            Assert.Equal("collect the bike", Assert.Single(brief.Personal!.Todos).Title);
            Assert.DoesNotContain("collect the bike", (await db.AppSecrets.SingleAsync()).Value);
            db.TodoItems.Single().CompletedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
            Assert.Empty((await refresh.RefreshAsync(false, default)).Personal!.Todos);
            Assert.Single(await db.AppSecrets.ToListAsync());
        }
        using var check = services.CreateScope();
        var reopened = new DailyBriefRefresh(check.ServiceProvider.GetRequiredService<AppDbContext>(), generator,
            config, new Lifetime(), clients);
        var saved = await reopened.LatestAsync(default);
        Assert.Equal(day, saved!.Brief.Day);
        Assert.Empty(saved.Brief.Personal!.Todos);
        Assert.NotNull(saved.Brief.RefreshedAt);
        await work.RemoveAsync("calendar", default);
        Assert.Null(await reopened.LatestAsync(default));
    }

    private sealed class Lifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => default;
        public CancellationToken ApplicationStopping => default;
        public CancellationToken ApplicationStopped => default;
        public void StopApplication() { }
    }
}
