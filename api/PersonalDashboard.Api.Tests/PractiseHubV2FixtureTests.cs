using System.Text.Json;
using System.Text.Json.Serialization;
using PersonalDashboard.Api.Contracts.PractiseHubV2;
using Xunit;

namespace PersonalDashboard.Api.Tests;

/// <summary>
/// Every versioned contract fixture deserialises, strictly, against the C# contract types.
/// The Hub keeps identical copies of these files.
/// </summary>
public class PractiseHubV2FixtureTests
{
    static readonly string Dir = Path.Combine(AppContext.BaseDirectory, "fixtures", "v2");
    static readonly JsonSerializerOptions Strict = new(JsonSerializerOptions.Web) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };

    static readonly Dictionary<string, Type> Payloads = new()
    {
        ["run.start"] = typeof(RunStartPayload), ["run.pivot"] = typeof(RunPivotPayload), ["run.archive"] = typeof(RunArchivePayload),
        ["response.save"] = typeof(ResponseSavePayload), ["step.complete"] = typeof(StepCompletePayload), ["step.undo"] = typeof(StepUndoPayload),
        ["session.save"] = typeof(SessionSavePayload), ["session.correct"] = typeof(SessionCorrectPayload), ["session.void"] = typeof(SessionVoidPayload),
        ["plan.publish"] = typeof(PlanPublishPayload), ["focus.park"] = typeof(FocusParkPayload), ["focus.resume"] = typeof(FocusResumePayload),
        ["preference.set"] = typeof(PreferenceSetPayload), ["preference.forget"] = typeof(PreferenceForgetPayload),
        ["commitment.agree"] = typeof(CommitmentAgreePayload), ["commitment.revise"] = typeof(CommitmentRevisePayload),
        ["commitment.resolve"] = typeof(CommitmentResolvePayload), ["book.checkpoint"] = typeof(BookCheckpointPayload),
        ["candidate.send"] = typeof(CandidateSendPayload), ["candidate.decide"] = typeof(CandidateDecidePayload),
        ["song.save"] = typeof(SongSavePayload), ["song.archive"] = typeof(SongArchivePayload), ["song.restore"] = typeof(SongArchivePayload),
        ["evidence.publish"] = typeof(EvidencePublishPayload), ["profile.publish"] = typeof(ProfilePublishPayload),
    };

    static IEnumerable<string> Files() => Directory.GetFiles(Dir, "*.json").Select(Path.GetFileName)!;

    public static TheoryData<string> All() { var d = new TheoryData<string>(); foreach (var f in Files()) d.Add(f); return d; }

    static Type TypeFor(string file) => file switch
    {
        "capabilities.json" => typeof(CapabilitiesResponse),
        _ when file.StartsWith("changes.page") => typeof(ChangesPage),
        _ when file.StartsWith("exchange.request.") => typeof(ExchangeRequest),
        "pairing.create.request.json" => typeof(PairingCreateRequest),
        "pairing.grants.request.json" => typeof(PairingGrantsRequest),
        _ when file.StartsWith("error.") => typeof(ProtocolError),
        _ when file.Contains(".receipt.") => typeof(CommandReceipt),
        _ when file.EndsWith(".request.json") => typeof(CommandEnvelope),
        _ => throw new InvalidOperationException("Unclassified fixture " + file),
    };

    [Theory]
    [MemberData(nameof(All))]
    public void Fixture_deserialises_against_the_contract(string file)
    {
        var json = File.ReadAllText(Path.Combine(Dir, file));
        var value = JsonSerializer.Deserialize(json, TypeFor(file), Strict);
        Assert.NotNull(value);
        if (value is CapabilitiesResponse caps)
        {
            Assert.Equal(V2Protocol.Version, caps.ProtocolVersion);
            Assert.Equal(PersonalDashboard.Api.PractiseHubV2.WritingCatalogue.Version, caps.CatalogueVersion);
        }
        if (value is CommandEnvelope env)
        {
            Assert.Equal(V2Protocol.Version, env.ProtocolVersion);
            Assert.Contains(env.Kind, V2Protocol.CommandKinds);
            var payload = env.Payload.Deserialize(Payloads[env.Kind], Strict);
            Assert.NotNull(payload);
        }
        if (value is CommandReceipt receipt) Assert.EndsWith($".receipt.{receipt.Status}.json", file);
    }

    [Fact]
    public void Every_command_kind_has_a_request_and_an_applied_receipt()
    {
        var files = Files().ToHashSet();
        foreach (var kind in V2Protocol.CommandKinds)
        {
            Assert.Contains($"{kind}.request.json", files);
            Assert.Contains($"{kind}.receipt.applied.json", files);
        }
        foreach (var status in new[] { "applied", "duplicate", "conflict", "rejected" })
            Assert.Contains(files, f => f.EndsWith($".receipt.{status}.json"));
    }

    [Fact]
    public void Fixtures_carry_no_machine_paths_except_the_refused_example()
    {
        foreach (var f in Files().Where(f => f != "evidence.publish.undeclared.request.json"))
            Assert.DoesNotContain(":/", File.ReadAllText(Path.Combine(Dir, f)).Replace("://", ""));
    }
}
