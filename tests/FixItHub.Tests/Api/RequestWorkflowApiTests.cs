using System.Net;
using FixItHub.Application.Models;
using FixItHub.Domain.Enums;

namespace FixItHub.Tests.Api;

/// <summary>Modules 3 and 4: creating requests, ownership, assignment, status transitions, work updates and completion.</summary>
public sealed class RequestWorkflowApiTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<CategoryDto> CategoryAsync(string name)
    {
        var coordinator = await factory.SignedInAsync(Accounts.Coordinator);
        var all = await (await coordinator.GetAsync("api/categories?activeOnly=false", Ct)).ReadAsync<List<CategoryDto>>();
        return all.Single(c => c.Name == name);
    }

    private async Task<Guid> TechnicianIdAsync(string displayName)
    {
        var coordinator = await factory.SignedInAsync(Accounts.Coordinator);
        var all = await (await coordinator.GetAsync("api/technicians", Ct)).ReadAsync<List<TechnicianDto>>();
        return all.Single(t => t.DisplayName == displayName).Id;
    }

    /// <summary>A new Submitted request for a seeded resident.</summary>
    private async Task<RequestDetailDto> NewRequestAsync(string email, string categoryName = "Plumbing", string title = "Test request")
    {
        var client = await factory.SignedInAsync(email);
        var category = await CategoryAsync(categoryName);
        var response = await client.PostJsonAsync("api/requests", new RequestInput(title, "Something is broken.", "Flat 1", category.Id, RequestPriority.Normal));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await response.ReadAsync<RequestDetailDto>();
    }

    /// <summary>Assigns the request to the technician and starts the work, so it is InProgress.</summary>
    private async Task<RequestDetailDto> InProgressAsync(string technicianEmail, string technicianName, string categoryName = "Plumbing")
    {
        var request = await NewRequestAsync(Accounts.Sara, categoryName);
        var coordinator = await factory.SignedInAsync(Accounts.Coordinator);
        Assert.Equal(HttpStatusCode.NoContent, (await coordinator.PostJsonAsync($"api/requests/{request.Id}/assign", new AssignInput(await TechnicianIdAsync(technicianName)))).StatusCode);
        var technician = await factory.SignedInAsync(technicianEmail);
        Assert.Equal(HttpStatusCode.NoContent, (await technician.PostAsync($"api/requests/{request.Id}/start", null, Ct)).StatusCode);
        return request;
    }

    // ------------------------------------------------------------------ creating and ownership

    [Fact]
    public async Task ANewRequest_IsSubmitted_AndOwnedByTheSignedInResident()
    {
        var created = await NewRequestAsync(Accounts.Ayesha);

        Assert.Equal(RequestStatus.Submitted, created.Status);
        Assert.Equal("Ayesha Khan", created.ResidentName); // taken from the token, not from the request body
        Assert.NotEqual(Guid.Empty, created.Id);
        Assert.Null(created.TechnicianName);
    }

    [Fact]
    public async Task ARequest_NeedsATitleADescriptionAndALocation_AndAnActiveCategory()
    {
        var resident = await factory.SignedInAsync(Accounts.Ayesha);
        var plumbing = await CategoryAsync("Plumbing");

        Assert.Equal(HttpStatusCode.BadRequest, (await resident.PostJsonAsync("api/requests", new RequestInput("", "d", "l", plumbing.Id, RequestPriority.Low))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await resident.PostJsonAsync("api/requests", new RequestInput("t", " ", "l", plumbing.Id, RequestPriority.Low))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await resident.PostJsonAsync("api/requests", new RequestInput("t", "d", "", plumbing.Id, RequestPriority.Low))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await resident.PostJsonAsync("api/requests", new RequestInput("t", "d", "l", Guid.NewGuid(), RequestPriority.Low))).StatusCode);

        var coordinator = await factory.SignedInAsync(Accounts.Coordinator);
        var carpentry = await CategoryAsync("Carpentry");
        await coordinator.PutJsonAsync($"api/categories/{carpentry.Id}", new CategoryInput("Carpentry", carpentry.Description, false));
        var inactive = await resident.PostJsonAsync("api/requests", new RequestInput("t", "d", "l", carpentry.Id, RequestPriority.Low));
        Assert.Equal(HttpStatusCode.BadRequest, inactive.StatusCode);
    }

    [Fact]
    public async Task OnlyAResident_CanSubmitRequests()
    {
        var coordinator = await factory.SignedInAsync(Accounts.Coordinator);
        var plumbing = await CategoryAsync("Plumbing");

        var response = await coordinator.PostJsonAsync("api/requests", new RequestInput("t", "d", "l", plumbing.Id, RequestPriority.Low));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task AResident_SeesOnlyTheirOwnRequests_AndIsBlockedFromAnotherResidentsRequest()
    {
        var ayesha = await factory.SignedInAsync(Accounts.Ayesha);
        var bilal = await factory.SignedInAsync(Accounts.Bilal);
        var bilalsRequest = await NewRequestAsync(Accounts.Bilal, title: "Bilal only");

        var ayeshasList = await ayesha.ListRequestsAsync();
        var blocked = await ayesha.GetAsync($"api/requests/{bilalsRequest.Id}", Ct);
        var owner = await bilal.GetAsync($"api/requests/{bilalsRequest.Id}", Ct);
        var missing = await ayesha.GetAsync($"api/requests/{Guid.NewGuid()}", Ct);

        Assert.DoesNotContain(ayeshasList, r => r.Id == bilalsRequest.Id);
        Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);   // another resident's request
        Assert.Equal(HttpStatusCode.OK, owner.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task TheRequestList_SearchesByTitleAndLocation_AndFiltersByStatusCategoryAndPriority()
    {
        var coordinator = await factory.SignedInAsync(Accounts.Coordinator);
        var plumbing = await CategoryAsync("Plumbing");

        var byTitle = await coordinator.ListRequestsAsync("?search=tap");
        var byLocation = await coordinator.ListRequestsAsync("?search=Flat%20303");
        var byStatus = await coordinator.ListRequestsAsync("?status=Completed");
        var byCategory = await coordinator.ListRequestsAsync($"?categoryId={plumbing.Id}");
        var byPriority = await coordinator.ListRequestsAsync("?priority=High&status=Submitted");

        Assert.All(byTitle, r => Assert.Contains("tap", r.Title, StringComparison.OrdinalIgnoreCase));
        Assert.NotEmpty(byTitle);
        Assert.All(byLocation, r => Assert.Contains("303", r.Location, StringComparison.Ordinal));
        Assert.All(byStatus, r => Assert.Equal(RequestStatus.Completed, r.Status));
        Assert.All(byCategory, r => Assert.Equal(plumbing.Id, r.CategoryId));
        Assert.All(byPriority, r => Assert.Equal(RequestPriority.High, r.Priority));
    }

    [Fact]
    public async Task AResident_CanEditOrCancelOnlyTheirOwnSubmittedRequest_AndACancelledRecordIsKept()
    {
        var request = await NewRequestAsync(Accounts.Ayesha, title: "To edit");
        var ayesha = await factory.SignedInAsync(Accounts.Ayesha);
        var bilal = await factory.SignedInAsync(Accounts.Bilal);
        var plumbing = await CategoryAsync("Plumbing");
        var edit = new RequestInput("Edited title", "New description", "New place", plumbing.Id, RequestPriority.High);

        Assert.Equal(HttpStatusCode.Forbidden, (await bilal.PutJsonAsync($"api/requests/{request.Id}", edit)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await bilal.PostAsync($"api/requests/{request.Id}/cancel", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await ayesha.PutJsonAsync($"api/requests/{request.Id}", edit)).StatusCode);
        var edited = await (await ayesha.GetAsync($"api/requests/{request.Id}", Ct)).ReadAsync<RequestDetailDto>();
        Assert.Equal("Edited title", edited.Title);

        Assert.Equal(HttpStatusCode.NoContent, (await ayesha.PostAsync($"api/requests/{request.Id}/cancel", null, Ct)).StatusCode);
        var cancelled = await (await ayesha.GetAsync($"api/requests/{request.Id}", Ct)).ReadAsync<RequestDetailDto>();
        Assert.Equal(RequestStatus.Cancelled, cancelled.Status);            // preserved, not deleted
        Assert.Equal(HttpStatusCode.Conflict, (await ayesha.PutJsonAsync($"api/requests/{request.Id}", edit)).StatusCode); // terminal
        Assert.Equal(HttpStatusCode.Conflict, (await ayesha.PostAsync($"api/requests/{request.Id}/cancel", null, Ct)).StatusCode);
    }

    [Fact]
    public async Task ARequestThatIsNoLongerSubmitted_CannotBeEditedOrCancelledByTheResident()
    {
        var request = await NewRequestAsync(Accounts.Ayesha);
        var coordinator = await factory.SignedInAsync(Accounts.Coordinator);
        await coordinator.PostJsonAsync($"api/requests/{request.Id}/assign", new AssignInput(await TechnicianIdAsync("Hassan Raza")));
        var ayesha = await factory.SignedInAsync(Accounts.Ayesha);
        var plumbing = await CategoryAsync("Plumbing");

        var edit = await ayesha.PutJsonAsync($"api/requests/{request.Id}", new RequestInput("x", "y", "z", plumbing.Id, RequestPriority.Low));
        var cancel = await ayesha.PostAsync($"api/requests/{request.Id}/cancel", null, Ct);

        Assert.Equal(HttpStatusCode.Conflict, edit.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, cancel.StatusCode);
    }

    // ------------------------------------------------------------------ assignment

    [Fact]
    public async Task AssigningAnEligibleTechnician_MovesTheRequestToAssigned_AndReassignmentIsAllowedWhileAssigned()
    {
        var request = await NewRequestAsync(Accounts.Ayesha, "Electrical");
        var coordinator = await factory.SignedInAsync(Accounts.Coordinator);
        var hassan = await TechnicianIdAsync("Hassan Raza");
        var mariam = await TechnicianIdAsync("Mariam Yousaf"); // both have the Electrical skill

        Assert.Equal(HttpStatusCode.NoContent, (await coordinator.PostJsonAsync($"api/requests/{request.Id}/assign", new AssignInput(hassan))).StatusCode);
        var assigned = await (await coordinator.GetAsync($"api/requests/{request.Id}", Ct)).ReadAsync<RequestDetailDto>();
        Assert.Equal(RequestStatus.Assigned, assigned.Status);
        Assert.Equal("Hassan Raza", assigned.TechnicianName);

        Assert.Equal(HttpStatusCode.NoContent, (await coordinator.PostJsonAsync($"api/requests/{request.Id}/assign", new AssignInput(mariam))).StatusCode);
        var reassigned = await (await coordinator.GetAsync($"api/requests/{request.Id}", Ct)).ReadAsync<RequestDetailDto>();
        Assert.Equal("Mariam Yousaf", reassigned.TechnicianName);
    }

    [Fact]
    public async Task AnInvalidAssignment_IsRejected_ATechnicianWithoutTheSkill_AnUnavailableOne_OrANonCoordinator()
    {
        var request = await NewRequestAsync(Accounts.Ayesha, "Plumbing");
        var coordinator = await factory.SignedInAsync(Accounts.Coordinator);
        var mariam = await TechnicianIdAsync("Mariam Yousaf"); // no Plumbing skill
        var hassan = await TechnicianIdAsync("Hassan Raza");

        var noSkill = await coordinator.PostJsonAsync($"api/requests/{request.Id}/assign", new AssignInput(mariam));
        Assert.Equal(HttpStatusCode.BadRequest, noSkill.StatusCode);

        var technicianEdit = await (await coordinator.GetAsync("api/technicians", Ct)).ReadAsync<List<TechnicianDto>>();
        var hassanDto = technicianEdit.Single(t => t.Id == hassan);
        await coordinator.PutJsonAsync($"api/technicians/{hassan}", new TechnicianUpdateInput(hassanDto.DisplayName, hassanDto.PhoneNumber, false, hassanDto.Categories.Select(c => c.Id).ToList()));
        var unavailable = await coordinator.PostJsonAsync($"api/requests/{request.Id}/assign", new AssignInput(hassan));
        Assert.Equal(HttpStatusCode.BadRequest, unavailable.StatusCode);
        await coordinator.PutJsonAsync($"api/technicians/{hassan}", new TechnicianUpdateInput(hassanDto.DisplayName, hassanDto.PhoneNumber, true, hassanDto.Categories.Select(c => c.Id).ToList()));

        var resident = await factory.SignedInAsync(Accounts.Ayesha);
        var byResident = await resident.PostJsonAsync($"api/requests/{request.Id}/assign", new AssignInput(hassan));
        Assert.Equal(HttpStatusCode.Forbidden, byResident.StatusCode);

        var unknown = await coordinator.PostJsonAsync($"api/requests/{request.Id}/assign", new AssignInput(Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task ACompletedOrCancelledRequest_CannotBeAssigned()
    {
        var coordinator = await factory.SignedInAsync(Accounts.Coordinator);
        var hassan = await TechnicianIdAsync("Hassan Raza");
        var completed = (await coordinator.ListRequestsAsync("?status=Completed")).First(r => r.CategoryName == "Plumbing");
        var cancelled = (await coordinator.ListRequestsAsync("?status=Cancelled")).First();

        Assert.Equal(HttpStatusCode.Conflict, (await coordinator.PostJsonAsync($"api/requests/{completed.Id}/assign", new AssignInput(hassan))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await coordinator.PostJsonAsync($"api/requests/{cancelled.Id}/assign", new AssignInput(hassan))).StatusCode);
    }

    // ------------------------------------------------------------------ technician work and completion

    [Fact]
    public async Task OnlyTheAssignedTechnician_CanStartWork_AndOnlyFromAssigned()
    {
        var request = await NewRequestAsync(Accounts.Sara, "Appliance Repair");
        var coordinator = await factory.SignedInAsync(Accounts.Coordinator);
        var hassan = await factory.SignedInAsync(Accounts.Hassan);
        var mariam = await factory.SignedInAsync(Accounts.Mariam);

        Assert.Equal(HttpStatusCode.Forbidden, (await mariam.PostAsync($"api/requests/{request.Id}/start", null, Ct)).StatusCode); // not assigned yet
        await coordinator.PostJsonAsync($"api/requests/{request.Id}/assign", new AssignInput(await TechnicianIdAsync("Mariam Yousaf")));

        Assert.Equal(HttpStatusCode.Forbidden, (await hassan.PostAsync($"api/requests/{request.Id}/start", null, Ct)).StatusCode);   // someone else's job
        Assert.Equal(HttpStatusCode.NoContent, (await mariam.PostAsync($"api/requests/{request.Id}/start", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await mariam.PostAsync($"api/requests/{request.Id}/start", null, Ct)).StatusCode);    // already InProgress
    }

    [Fact]
    public async Task ATechnician_SeesOnlyAssignedRequests_AndCannotOpenOthers()
    {
        var mariam = await factory.SignedInAsync(Accounts.Mariam);
        var hassan = await factory.SignedInAsync(Accounts.Hassan);
        var coordinator = await factory.SignedInAsync(Accounts.Coordinator);
        var mine = await mariam.ListRequestsAsync();
        var hassansJob = (await hassan.ListRequestsAsync()).First();

        Assert.NotEmpty(mine);
        Assert.All(mine, r => Assert.Equal("Mariam Yousaf", r.TechnicianName));
        Assert.Equal(HttpStatusCode.Forbidden, (await mariam.GetAsync($"api/requests/{hassansJob.Id}", Ct)).StatusCode);
        Assert.True((await coordinator.ListRequestsAsync()).Count >= mine.Count);
    }

    [Fact]
    public async Task WorkUpdates_AreOnlyAllowedWhileInProgress_WithANoteAndNonNegativeMinutes()
    {
        var request = await NewRequestAsync(Accounts.Sara, "Plumbing");
        var coordinator = await factory.SignedInAsync(Accounts.Coordinator);
        var hassan = await factory.SignedInAsync(Accounts.Hassan);
        await coordinator.PostJsonAsync($"api/requests/{request.Id}/assign", new AssignInput(await TechnicianIdAsync("Hassan Raza")));

        Assert.Equal(HttpStatusCode.Conflict, (await hassan.PostJsonAsync($"api/requests/{request.Id}/updates", new WorkUpdateInput("early", 5))).StatusCode); // still Assigned
        await hassan.PostAsync($"api/requests/{request.Id}/start", null, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, (await hassan.PostJsonAsync($"api/requests/{request.Id}/updates", new WorkUpdateInput("  ", 5))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await hassan.PostJsonAsync($"api/requests/{request.Id}/updates", new WorkUpdateInput("note", -1))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await hassan.PostJsonAsync($"api/requests/{request.Id}/updates", new WorkUpdateInput("Found the leak.", 25))).StatusCode);
    }

    [Fact]
    public async Task ResidentsReadTheWorkHistoryOfTheirOwnRequest_ButCannotAddUpdates()
    {
        var request = await InProgressAsync(Accounts.Hassan, "Hassan Raza");
        var hassan = await factory.SignedInAsync(Accounts.Hassan);
        await hassan.PostJsonAsync($"api/requests/{request.Id}/updates", new WorkUpdateInput("First visit.", 20));
        await hassan.PostJsonAsync($"api/requests/{request.Id}/updates", new WorkUpdateInput("Second visit.", 15));
        var sara = await factory.SignedInAsync(Accounts.Sara);

        var detail = await (await sara.GetAsync($"api/requests/{request.Id}", Ct)).ReadAsync<RequestDetailDto>();
        var add = await sara.PostJsonAsync($"api/requests/{request.Id}/updates", new WorkUpdateInput("hack", 1));

        Assert.Equal(["First visit.", "Second visit."], detail.WorkUpdates.Select(w => w.Note)); // ordered history
        Assert.Equal(35, detail.TotalMinutes);
        Assert.Equal(HttpStatusCode.Forbidden, add.StatusCode);
    }

    [Fact]
    public async Task Completion_NeedsASummary_AndAtLeastOneWorkUpdate_AndSavesEverythingTogether()
    {
        var request = await InProgressAsync(Accounts.Hassan, "Hassan Raza");
        var hassan = await factory.SignedInAsync(Accounts.Hassan);

        Assert.Equal(HttpStatusCode.BadRequest, (await hassan.PostJsonAsync($"api/requests/{request.Id}/complete", new CompleteInput(""))).StatusCode);          // no summary
        Assert.Equal(HttpStatusCode.BadRequest, (await hassan.PostJsonAsync($"api/requests/{request.Id}/complete", new CompleteInput("All fixed."))).StatusCode); // no work update yet

        var done = await hassan.PostJsonAsync($"api/requests/{request.Id}/complete", new CompleteInput("All fixed.", "Replaced the washer.", 45));
        Assert.Equal(HttpStatusCode.NoContent, done.StatusCode);

        var detail = await (await hassan.GetAsync($"api/requests/{request.Id}", Ct)).ReadAsync<RequestDetailDto>();
        Assert.Equal(RequestStatus.Completed, detail.Status);
        Assert.Equal("All fixed.", detail.CompletionSummary);
        Assert.NotNull(detail.CompletedAtUtc);
        Assert.Single(detail.WorkUpdates);          // the final update was saved in the same transaction
        Assert.Equal(45, detail.TotalMinutes);

        // terminal: no more updates, completion or assignment
        Assert.Equal(HttpStatusCode.Conflict, (await hassan.PostJsonAsync($"api/requests/{request.Id}/complete", new CompleteInput("again", "x", 1))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await hassan.PostJsonAsync($"api/requests/{request.Id}/updates", new WorkUpdateInput("late", 1))).StatusCode);
    }

    [Fact]
    public async Task APersistedState_SurvivesRefreshingThePage()
    {
        var request = await NewRequestAsync(Accounts.Ayesha, title: "Persisted");
        var first = await (await (await factory.SignedInAsync(Accounts.Ayesha)).GetAsync($"api/requests/{request.Id}", Ct)).ReadAsync<RequestDetailDto>();
        var again = await (await (await factory.SignedInAsync(Accounts.Ayesha)).GetAsync($"api/requests/{request.Id}", Ct)).ReadAsync<RequestDetailDto>();

        Assert.Equal(first.Title, again.Title);
        Assert.Equal(RequestStatus.Submitted, again.Status);
    }
}
