namespace PersonalDashboard.Api.Domain;

public sealed class WorkBriefConnection
{
    public string Source { get; set; } = "";
    public string Ciphertext { get; set; } = "";
    public long Version { get; set; }
}

public sealed class WorkBriefNote
{
    public int Id { get; set; }
    public string Scope { get; set; } = "";
    public string Target { get; set; } = "";
    public string? ItemKey { get; set; }
    public string Text { get; set; } = "";
    public DateOnly Day { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
