namespace FixItHub.Domain.Entities;

/// <summary>A kind of maintenance work (Plumbing, Electrical ...). A category that requests refer to is deactivated, never deleted.</summary>
public class ServiceCategory
{
    public const int NameMaxLength = 80;
    public const int DescriptionMaxLength = 400;

    public Guid Id { get; set; } = Guid.NewGuid();

    public string Name { get; set; } = string.Empty;

    public string Description { get; set; } = string.Empty;

    public bool IsActive { get; set; } = true;

    public ICollection<TechnicianCategory> TechnicianCategories { get; set; } = [];

    public ICollection<MaintenanceRequest> Requests { get; set; } = [];
}
