using Microsoft.EntityFrameworkCore;

namespace PersonalDashboard.Api.PractiseHubV2;

/// <summary>EF configuration for the v2 practice tables: keys, uniqueness and lookup indexes.</summary>
internal static class PracticeModel
{
    internal static void Configure(ModelBuilder b)
    {
        b.Entity<PracticeOperation>().HasIndex(x => new { x.OwnerId, x.OperationId }).IsUnique();
        b.Entity<PracticeOperation>().Property(x => x.Kind).HasMaxLength(40);
        b.Entity<PracticeOperation>().Property(x => x.BodyHash).HasMaxLength(64);
        b.Entity<PracticeOperation>().Property(x => x.Status).HasMaxLength(16);
        b.Entity<PracticeOperation>().Property(x => x.DeviceId).HasMaxLength(80);

        b.Entity<PracticeChange>().HasKey(x => x.Seq);
        b.Entity<PracticeChange>().HasIndex(x => new { x.OwnerId, x.Scope, x.Seq });
        b.Entity<PracticeChange>().HasIndex(x => new { x.OwnerId, x.Scope, x.EntityKind, x.EntityId, x.Seq });
        b.Entity<PracticeChange>().Property(x => x.Scope).HasMaxLength(32);
        b.Entity<PracticeChange>().Property(x => x.EntityKind).HasMaxLength(32);

        b.Entity<PracticePreview>().Property(x => x.Id).ValueGeneratedNever();

        b.Entity<PracticeRun>().Property(x => x.Id).ValueGeneratedNever();
        b.Entity<PracticeRun>().HasIndex(x => new { x.OwnerId, x.State, x.RunKind });
        foreach (var p in new[] { "ProgrammeId", "ProgrammeVersion", "RunKind", "State" })
            b.Entity<PracticeRun>().Property(p).HasMaxLength(80);
        b.Entity<PracticeRun>().Property(x => x.Purpose).HasMaxLength(400);

        b.Entity<PracticeStepSnapshot>().HasIndex(x => new { x.RunId, x.StepId, x.Revision }).IsUnique();
        b.Entity<PracticeStepSnapshot>().HasIndex(x => new { x.OwnerId, x.RunId, x.State });
        b.Entity<PracticeStepSnapshot>().Property(x => x.Area).HasMaxLength(40);
        b.Entity<PracticeStepSnapshot>().Property(x => x.State).HasMaxLength(16);
        b.Entity<PracticeStepSnapshot>().Property(x => x.PromptRef).HasMaxLength(120);
        b.Entity<PracticeStepSnapshot>().Property(x => x.StoppingRule).HasMaxLength(400);
        b.Entity<PracticeStepSnapshot>().Property(x => x.ReviewGate).HasMaxLength(400);

        b.Entity<PracticeResponse>().Property(x => x.Id).ValueGeneratedNever();
        b.Entity<PracticeResponse>().HasIndex(x => new { x.OwnerId, x.RunId, x.StepId });
        b.Entity<PracticeResponse>().Property(x => x.FieldId).HasMaxLength(80);
        b.Entity<PracticeResponse>().Property(x => x.Mode).HasMaxLength(16);
        b.Entity<PracticeResponse>().Property(x => x.NoteRef).HasMaxLength(600);
        b.Entity<PracticeResponse>().Property(x => x.DeviceId).HasMaxLength(80);

        b.Entity<PracticeCompletion>().Property(x => x.Id).ValueGeneratedNever();
        b.Entity<PracticeCompletion>().HasIndex(x => new { x.OwnerId, x.RunId, x.StepId, x.StepRevision, x.Generation }).IsUnique();
        b.Entity<PracticeCompletion>().Property(x => x.State).HasMaxLength(16);
        b.Entity<PracticeCompletion>().Property(x => x.Mode).HasMaxLength(16);
        b.Entity<PracticeCompletion>().Property(x => x.DeviceId).HasMaxLength(80);

        b.Entity<PracticeSessionRecord>().Property(x => x.Id).ValueGeneratedNever();
        b.Entity<PracticeSessionRecord>().HasIndex(x => new { x.OwnerId, x.LocalDate });
        b.Entity<PracticeSessionRecord>().Property(x => x.Source).HasMaxLength(24);
        b.Entity<PracticeSessionRecord>().Property(x => x.PrimaryInstrument).HasMaxLength(16);
        b.Entity<PracticeSessionRecord>().Property(x => x.TimeZone).HasMaxLength(64);
        b.Entity<PracticeSessionRecord>().Property(x => x.State).HasMaxLength(16);

        b.Entity<PracticeSegment>().Property(x => x.Id).ValueGeneratedNever();
        b.Entity<PracticeSegment>().HasIndex(x => x.SessionId);
        b.Entity<PracticeSegment>().HasIndex(x => x.SourceRef);
        b.Entity<PracticeSegment>().Property(x => x.DeviceId).HasMaxLength(80);
        b.Entity<PracticeSegment>().Property(x => x.TimeZone).HasMaxLength(64);
        b.Entity<PracticeSegment>().Property(x => x.SourceRef).HasMaxLength(120);

        b.Entity<PracticeSessionRevision>().HasIndex(x => new { x.SessionId, x.Revision }).IsUnique();

        b.Entity<PracticeAllocation>().HasIndex(x => new { x.SessionId, x.HabitId }).IsUnique();
        b.Entity<PracticeAllocation>().HasIndex(x => new { x.OwnerId, x.HabitId, x.LocalDate });
        b.Entity<PracticeAllocation>().HasIndex(x => x.WorkoutRef);
        b.Entity<PracticeAllocation>().Property(x => x.State).HasMaxLength(16);
        b.Entity<PracticeAllocation>().Property(x => x.Reason).HasMaxLength(80);
        b.Entity<PracticeAllocation>().Property(x => x.WorkoutRef).HasMaxLength(120);

        b.Entity<PracticeReview>().Property(x => x.Id).ValueGeneratedNever();
        b.Entity<PracticeReview>().HasIndex(x => new { x.OwnerId, x.Kind, x.SubjectId, x.SubjectRevision, x.SubjectRef }).IsUnique();
        b.Entity<PracticeReview>().HasIndex(x => new { x.OwnerId, x.State });
        b.Entity<PracticeReview>().Property(x => x.Kind).HasMaxLength(24);
        b.Entity<PracticeReview>().Property(x => x.State).HasMaxLength(16);
        b.Entity<PracticeReview>().Property(x => x.SubjectRef).HasMaxLength(120);

        b.Entity<PracticePlan>().Property(x => x.Id).ValueGeneratedNever();
        b.Entity<PracticePlan>().HasIndex(x => new { x.OwnerId, x.Scope });
        b.Entity<PracticePlan>().Property(x => x.Scope).HasMaxLength(40);
        b.Entity<PracticePlan>().Property(x => x.Priority).HasMaxLength(40);
        b.Entity<PracticePlan>().Property(x => x.TaskId).HasMaxLength(120);
        b.Entity<PracticePlan>().Property(x => x.Reason).HasMaxLength(600);
        b.Entity<PracticePlan>().Property(x => x.NextAction).HasMaxLength(400);

        b.Entity<PracticePark>().Property(x => x.Id).ValueGeneratedNever();
        // One parked row per owner and scope (Postgres partial unique index).
        b.Entity<PracticePark>().HasIndex(x => new { x.OwnerId, x.Scope }).IsUnique().HasFilter("\"State\" = 'parked'");
        b.Entity<PracticePark>().Property(x => x.Scope).HasMaxLength(40);
        b.Entity<PracticePark>().Property(x => x.State).HasMaxLength(16);
        b.Entity<PracticePark>().Property(x => x.Reason).HasMaxLength(600);
        b.Entity<PracticePark>().Property(x => x.NextAction).HasMaxLength(400);

        b.Entity<PracticePreference>().Property(x => x.Id).ValueGeneratedNever();
        b.Entity<PracticePreference>().HasIndex(x => new { x.OwnerId, x.Kind, x.State });
        b.Entity<PracticePreference>().Property(x => x.Kind).HasMaxLength(24);
        b.Entity<PracticePreference>().Property(x => x.Key).HasMaxLength(80);
        b.Entity<PracticePreference>().Property(x => x.Value).HasMaxLength(400);
        b.Entity<PracticePreference>().Property(x => x.State).HasMaxLength(16);

        b.Entity<PracticeCommitment>().Property(x => x.Id).ValueGeneratedNever();
        b.Entity<PracticeCommitment>().HasIndex(x => new { x.OwnerId, x.State, x.DueUtc });
        b.Entity<PracticeCommitment>().Property(x => x.Deliverable).HasMaxLength(400);
        b.Entity<PracticeCommitment>().Property(x => x.ProofRequested).HasMaxLength(400);
        b.Entity<PracticeCommitment>().Property(x => x.NextAction).HasMaxLength(400);
        b.Entity<PracticeCommitment>().Property(x => x.TimeZone).HasMaxLength(64);
        b.Entity<PracticeCommitment>().Property(x => x.Channel).HasMaxLength(16);
        b.Entity<PracticeCommitment>().Property(x => x.State).HasMaxLength(16);
        b.Entity<PracticeCommitment>().Property(x => x.Outcome).HasMaxLength(16);
        b.Entity<PracticeCommitment>().Property(x => x.OutcomeNote).HasMaxLength(400);

        b.Entity<PracticeReminderDelivery>().HasIndex(x => new { x.CommitmentId, x.CommitmentRevision }).IsUnique();
        b.Entity<PracticeReminderDelivery>().Property(x => x.Channel).HasMaxLength(16);
        b.Entity<PracticeReminderDelivery>().Property(x => x.State).HasMaxLength(16);
        b.Entity<PracticeReminderDelivery>().Property(x => x.Reason).HasMaxLength(200);

        b.Entity<PracticeCandidate>().Property(x => x.Id).ValueGeneratedNever();
        b.Entity<PracticeCandidate>().HasIndex(x => new { x.OwnerId, x.State });
        b.Entity<PracticeCandidate>().Property(x => x.Passage).HasMaxLength(2000);
        b.Entity<PracticeCandidate>().Property(x => x.IntendedEffect).HasMaxLength(400);
        b.Entity<PracticeCandidate>().Property(x => x.Section).HasMaxLength(80);
        b.Entity<PracticeCandidate>().Property(x => x.State).HasMaxLength(24);
        b.Entity<PracticeCandidate>().Property(x => x.DecisionNote).HasMaxLength(400);

        b.Entity<PracticeBookCheckpoint>().Property(x => x.Id).ValueGeneratedNever();
        foreach (var p in new[] { "BookId", "Unit", "Stage", "Field", "Source" })
            b.Entity<PracticeBookCheckpoint>().Property(p).HasMaxLength(120);

        b.Entity<PracticeEvidence>().Property(x => x.Id).ValueGeneratedNever();
        b.Entity<PracticeEvidence>().Property(x => x.Kind).HasMaxLength(16);

        b.Entity<PracticeSongRevision>().HasIndex(x => new { x.SongUid, x.Revision }).IsUnique();
        b.Entity<PracticeSongRevision>().Property(x => x.Origin).HasMaxLength(16);

        b.Entity<PracticePairing>().Property(x => x.Id).ValueGeneratedNever();
        b.Entity<PracticePairing>().HasIndex(x => x.OwnerId);
        b.Entity<PracticePairing>().Property(x => x.Name).HasMaxLength(80);
        b.Entity<PracticePairing>().Property(x => x.DeviceId).HasMaxLength(80);
        b.Entity<PracticePairing>().Property(x => x.Verifier).HasMaxLength(128);
        b.Entity<PracticePairing>().Property(x => x.Salt).HasMaxLength(64);
    }
}
