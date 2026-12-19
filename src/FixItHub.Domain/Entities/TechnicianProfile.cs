namespace FixItHub.Domain.Entities;

/// <summary>
/// Extra information about a Technician user (the login itself lives in Identity; <see cref="UserId"/> links to it, so there is
/// no second password store). A technician has many assignments and many skills (categories).
/// </summary>
public class TechnicianProfile
{
    public const int NameMaxLength = 120;
    public const int PhoneMaxLength = 30;

    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>The Identity user id of this technician.</summary>
    public string UserId { get; set; } = string.Empty;

    public string DisplayName { get; set; } = string.Empty;

    public string PhoneNumber { get; set; } = string.Empty;

    public bool IsAvailable { get; set; } = true;

    public ICollection<TechnicianCategory> TechnicianCategories { get; set; } = [];

    public ICollection<MaintenanceRequest> AssignedRequests { get; set; } = [];

    public bool HasSkill(Guid categoryId) => TechnicianCategories.Any(link => link.ServiceCategoryId == categoryId);
}
