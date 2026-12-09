using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Endpoints;
using PersonalDashboard.Api.Writing;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public class SongAnvilAndLyricTests
{
    private static AppDbContext NewDb() =>
        new(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"song-tests-{Guid.NewGuid()}")
            .Options);

    [Fact]
    public void LyricAnalyzer_Rewards_Imagery_And_Edits_And_Flags_Cliches()
    {
        const string initial = "Sodium lamps bleed rust into the tide\nBoots wet on gravel";
        const string revised =
            "Sodium lamps bleed rust into the tide\n" +
            "Your denim cuffs still smell of cedar smoke\n" +
            "Two ferry bells across the harbour mouth\n" +
            "Count out the bars before the cables broke\n\n" +
            "Leave the porch light burning through the gale\n" +
            "Half a chord hanging on a rusted nail\n" +
            "If the morning tide takes what we swore\n" +
            "We will read the waterline along the door";

        const string cliched =
            "My broken heart will fade away\n" +
            "Through the storm I find my way\n" +
            "Tears fall in the darkest night\n" +
            "Cold as ice and hold on tight";

        var strong = LyricAnalyzer.Analyze(revised, initial, "Half a chord hanging on a rusted nail");
        var weak = LyricAnalyzer.Analyze(cliched, cliched, null);

        Assert.True(strong.EditRatio > 0.4);
        Assert.Equal(0, weak.EditRatio);
        Assert.True(weak.ClichesFound.Count >= 4);
        Assert.True(strong.SpokeScores["imagery_wordcraft"] > weak.SpokeScores["imagery_wordcraft"]);
        Assert.True(strong.OverallBaseScore > weak.OverallBaseScore);
    }

    [Fact]
    public async Task Anvil_Enforces_Strict_Two_Slot_Cap_Until_Shipped()
    {
        await using var db = NewDb();

        var (s1, e1, c1) = await SongAnvilEndpoints.CreateAsync(db, new SongCreateInput("Song One", "anvil", true, false, null, "Cedar smoke on the string"));
        var (s2, e2, c2) = await SongAnvilEndpoints.CreateAsync(db, new SongCreateInput("Song Two", "anvil", true, false, null, "Rainwater on the amp"));
        var (s3, e3, c3) = await SongAnvilEndpoints.CreateAsync(db, new SongCreateInput("Song Three", "anvil", true, false, null, "Third attempt"));

        Assert.NotNull(s1); Assert.Null(e1); Assert.False(c1);
        Assert.NotNull(s2); Assert.Null(e2); Assert.False(c2);
        Assert.Null(s3); Assert.NotNull(e3); Assert.True(c3); // 3rd Anvil song blocked with Conflict

        // Shipping Song One frees a slot
        var (shipped, errShip, _) = await SongAnvilEndpoints.UpdateAsync(db, s1!.Id, new SongUpdateInput(Stage: "shipped"));
        Assert.NotNull(shipped); Assert.Null(errShip); Assert.False(shipped!.InAnvil);

        var (s3Now, e3Now, c3Now) = await SongAnvilEndpoints.CreateAsync(db, new SongCreateInput("Song Three", "anvil", true, false, null, "Now fits on Anvil"));
        Assert.NotNull(s3Now); Assert.Null(e3Now); Assert.False(c3Now);
    }
}
