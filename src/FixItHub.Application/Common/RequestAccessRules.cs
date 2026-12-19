using FixItHub.Application.Models;
using FixItHub.Domain.Common;

namespace FixItHub.Application.Common;

/// <summary>The one ownership rule for reading a request, shared by the request API and the assistant: resident = own, technician = assigned, coordinator = all.</summary>
public static class RequestAccessRules
{
    public static bool CanView(CurrentUser user, RequestAccessInfo access) => user.Role switch
    {
        Roles.Coordinator => true,
        Roles.Resident => access.ResidentId == user.UserId,
        Roles.Technician => access.TechnicianUserId == user.UserId,
        _ => false,
    };
}
