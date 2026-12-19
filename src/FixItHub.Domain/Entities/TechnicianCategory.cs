namespace FixItHub.Domain.Entities;

/// <summary>The explicit join entity of the many-to-many relationship between technicians and categories (one row per skill).</summary>
public class TechnicianCategory
{
    public Guid TechnicianProfileId { get; set; }

    public TechnicianProfile? TechnicianProfile { get; set; }

    public Guid ServiceCategoryId { get; set; }

    public ServiceCategory? ServiceCategory { get; set; }
}
