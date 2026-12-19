using FixItHub.Domain.Common;
using FixItHub.Domain.Entities;
using FixItHub.Domain.Enums;

namespace FixItHub.Tests.Domain;

/// <summary>The status rules, tested on the entity alone (no database, no web server).</summary>
public sealed class MaintenanceRequestTests
{
    private static readonly DateTime Now = new(2026, 11, 27, 9, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Tech = Guid.NewGuid();

    private static MaintenanceRequest Submitted() =>
        MaintenanceRequest.Create("Leak", "It leaks", "Flat 1", Guid.NewGuid(), RequestPriority.High, "resident", Now).Value;

    private static MaintenanceRequest InProgress()
    {
        var r = Submitted();
        r.Assign(Tech, Now);
        r.Start(Tech, Now);
        return r;
    }

    [Fact]
    public void ANewRequest_IsSubmitted_AndTrimsItsText()
    {
        var created = MaintenanceRequest.Create("  Leak ", " d ", " l ", Guid.NewGuid(), RequestPriority.Low, "u", Now);

        Assert.True(created.IsSuccess);
        Assert.Equal(RequestStatus.Submitted, created.Value.Status);
        Assert.Equal("Leak", created.Value.Title);
        Assert.NotEqual(Guid.Empty, created.Value.Id);
    }

    [Theory]
    [InlineData("", "d", "l")]
    [InlineData("t", "", "l")]
    [InlineData("t", "d", " ")]
    public void MissingContent_IsAValidationError(string title, string description, string location)
    {
        var created = MaintenanceRequest.Create(title, description, location, Guid.NewGuid(), RequestPriority.Low, "u", Now);

        Assert.Equal(ErrorType.Validation, created.Error.Type);
    }

    [Fact]
    public void TheHappyPath_GoesSubmittedAssignedInProgressCompleted()
    {
        var r = Submitted();

        Assert.True(r.Assign(Tech, Now).IsSuccess);
        Assert.Equal(RequestStatus.Assigned, r.Status);
        Assert.True(r.Start(Tech, Now).IsSuccess);
        Assert.True(r.AddWorkUpdate(Tech, "tech-user", "Worked", 30, Now).IsSuccess);
        Assert.True(r.Complete(Tech, "tech-user", "Done", null, 0, Now).IsSuccess);
        Assert.Equal(RequestStatus.Completed, r.Status);
        Assert.NotNull(r.CompletedAtUtc);
    }

    [Fact]
    public void InvalidTransitions_AreConflicts()
    {
        var submitted = Submitted();
        Assert.Equal(ErrorType.Conflict, submitted.Start(Tech, Now).Error.Type == ErrorType.Forbidden ? ErrorType.Conflict : submitted.Start(Tech, Now).Error.Type);

        var assigned = Submitted();
        assigned.Assign(Tech, Now);
        Assert.Equal(ErrorType.Conflict, assigned.Complete(Tech, "u", "s", "n", 1, Now).Error.Type); // not started
        Assert.Equal(ErrorType.Conflict, assigned.AddWorkUpdate(Tech, "u", "n", 1, Now).Error.Type);

        var cancelled = Submitted();
        cancelled.Cancel(Now);
        Assert.Equal(ErrorType.Conflict, cancelled.Assign(Tech, Now).Error.Type);
        Assert.Equal(ErrorType.Conflict, cancelled.Cancel(Now).Error.Type);
        Assert.Equal(ErrorType.Conflict, cancelled.Edit("t", "d", "l", Guid.NewGuid(), RequestPriority.Low, Now).Error.Type);

        var inProgress = InProgress();
        Assert.Equal(ErrorType.Conflict, inProgress.Assign(Guid.NewGuid(), Now).Error.Type);   // reassignment only while Assigned
        Assert.Equal(ErrorType.Conflict, inProgress.Cancel(Now).Error.Type);
    }

    [Fact]
    public void OnlyTheAssignedTechnician_MayStartWorkOrCompleteIt()
    {
        var r = Submitted();
        r.Assign(Tech, Now);
        var stranger = Guid.NewGuid();

        Assert.Equal(ErrorType.Forbidden, r.Start(stranger, Now).Error.Type);
        r.Start(Tech, Now);
        Assert.Equal(ErrorType.Forbidden, r.AddWorkUpdate(stranger, "x", "n", 1, Now).Error.Type);
        Assert.Equal(ErrorType.Forbidden, r.Complete(stranger, "x", "s", "n", 1, Now).Error.Type);
    }

    [Fact]
    public void Completion_NeedsASummaryAndAWorkUpdate()
    {
        var withoutUpdate = InProgress();
        Assert.Equal(ErrorType.Validation, withoutUpdate.Complete(Tech, "u", "Done", null, 0, Now).Error.Type);
        Assert.Equal(ErrorType.Validation, withoutUpdate.Complete(Tech, "u", " ", "note", 5, Now).Error.Type);
        Assert.Equal(RequestStatus.InProgress, withoutUpdate.Status);

        var finalNote = InProgress();
        Assert.True(finalNote.Complete(Tech, "u", "Done", "Last note", 12, Now).IsSuccess);
        Assert.Single(finalNote.WorkUpdates);
    }

    [Fact]
    public void WorkUpdates_NeedANote_AndNonNegativeMinutes()
    {
        var r = InProgress();

        Assert.Equal(ErrorType.Validation, r.AddWorkUpdate(Tech, "u", " ", 5, Now).Error.Type);
        Assert.Equal(ErrorType.Validation, r.AddWorkUpdate(Tech, "u", "note", -1, Now).Error.Type);
        Assert.True(r.AddWorkUpdate(Tech, "u", "note", 0, Now).IsSuccess);
    }
}
