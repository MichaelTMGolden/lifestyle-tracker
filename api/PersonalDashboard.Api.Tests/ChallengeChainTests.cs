using PersonalDashboard.Api.Challenges;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Endpoints;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public class ChallengeChainTests
{
    private static readonly DateOnly Today = new(2026, 12, 8);

    private static Challenge Avoid(int target, int startDaysAgo) => new()
    {
        Name = "No YouTube", Mode = ChallengeMode.Daily, Kind = ChallengeProgress.KindAvoid, Strict = true,
        Target = target, StartDate = Today.AddDays(-startDaysAgo),
    };

    [Fact]
    public void Avoid_counts_unlogged_past_days_as_clean_and_leaves_today_open()
    {
        var c = Avoid(30, 10);
        var p = ChallengeProgress.Compute(c, Today);
        Assert.Equal(10, p.CurrentStreak);
        Assert.Equal(10, p.BestStreak);
        Assert.Equal(10, p.DaysDone);
        Assert.False(p.IsComplete);
    }

    [Fact]
    public void A_slip_restarts_the_chain_but_keeps_the_best_run()
    {
        var c = Avoid(30, 10);
        Assert.True(ApiEndpoints.SetChallengeDay(c, Today.AddDays(-4), "slip", "bored after work", Today).Ok);
        var p = ChallengeProgress.Compute(c, Today);
        Assert.Equal(3, p.CurrentStreak);  // the three days since the slip
        Assert.Equal(6, p.BestStreak);     // the six days before it
        Assert.Equal("bored after work", c.Entries.Single().Label);

        // Confirming today extends the current chain.
        Assert.True(ApiEndpoints.SetChallengeDay(c, Today, "clean", null, Today).Ok);
        Assert.Equal(4, ChallengeProgress.Compute(c, Today).CurrentStreak);
    }

    [Fact]
    public void Back_filling_a_forgotten_day_repairs_the_chain()
    {
        var c = Avoid(30, 10);
        ApiEndpoints.SetChallengeDay(c, Today.AddDays(-4), "slip", null, Today);
        Assert.True(ApiEndpoints.SetChallengeDay(c, Today.AddDays(-4), "clean", null, Today).Ok);
        Assert.Empty(c.Entries); // a past clean day needs no row
        Assert.Equal(10, ChallengeProgress.Compute(c, Today).CurrentStreak);

        var pulls = new Challenge { Name = "Pull-ups", Mode = ChallengeMode.Daily, Strict = true, Target = 30, StartDate = Today.AddDays(-3) };
        ApiEndpoints.SetChallengeDay(pulls, Today.AddDays(-3), "done", null, Today);
        ApiEndpoints.SetChallengeDay(pulls, Today.AddDays(-1), "done", null, Today);
        Assert.Equal(1, ChallengeProgress.Compute(pulls, Today).CurrentStreak);
        ApiEndpoints.SetChallengeDay(pulls, Today.AddDays(-2), "done", null, Today); // the forgotten one
        Assert.Equal(3, ChallengeProgress.Compute(pulls, Today).CurrentStreak);
    }

    [Fact]
    public void Finishing_is_kept_after_a_later_slip()
    {
        var c = Avoid(5, 10);
        Assert.True(ChallengeProgress.Compute(c, Today).IsComplete);
        ApiEndpoints.SetChallengeDay(c, Today, "slip", null, Today);
        var p = ChallengeProgress.Compute(c, Today);
        Assert.Equal(0, p.CurrentStreak);
        Assert.True(p.IsComplete);
        Assert.Equal(1, p.Progress);
    }

    [Fact]
    public void Days_are_validated_by_kind_and_date()
    {
        var c = Avoid(30, 10);
        Assert.False(ApiEndpoints.SetChallengeDay(c, Today.AddDays(1), "slip", null, Today).Ok);   // future
        Assert.False(ApiEndpoints.SetChallengeDay(c, Today.AddDays(-11), "slip", null, Today).Ok); // before start
        Assert.False(ApiEndpoints.SetChallengeDay(c, Today, "done", null, Today).Ok);              // not an avoid state

        var doIt = new Challenge { Name = "Pull-ups", Mode = ChallengeMode.Daily, Target = 30, StartDate = Today.AddDays(-3) };
        Assert.False(ApiEndpoints.SetChallengeDay(doIt, Today, "slip", null, Today).Ok);
        var count = new Challenge { Name = "Songs", Mode = ChallengeMode.Quantity, Target = 100, StartDate = Today };
        Assert.False(ApiEndpoints.SetChallengeDay(count, Today, "done", null, Today).Ok);
    }

    [Fact]
    public void Dto_reports_kind_best_run_and_slips()
    {
        var c = Avoid(30, 10);
        ApiEndpoints.SetChallengeDay(c, Today.AddDays(-4), "slip", "late night", Today);
        var dto = ChallengeProgress.ToDto(c, Today);
        Assert.Equal("avoid", dto.Kind);
        Assert.Equal(6, dto.BestStreak);
        Assert.True(dto.Entries.Single().IsSlip);
    }
}
