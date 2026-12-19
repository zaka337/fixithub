namespace FixItHub.Domain.Common;

/// <summary>The three roles of the system. Public registration can only ever create a Resident.</summary>
public static class Roles
{
    public const string Coordinator = "Coordinator";
    public const string Technician = "Technician";
    public const string Resident = "Resident";

    public static readonly string[] All = [Coordinator, Technician, Resident];
}
