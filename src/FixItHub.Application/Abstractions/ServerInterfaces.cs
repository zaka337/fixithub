using FixItHub.Application.Models;
using FixItHub.Domain.Common;
using FixItHub.Domain.Entities;

namespace FixItHub.Application.Abstractions;

// The server-side abstractions. Application defines them; Infrastructure implements them (Dependency Inversion).

/// <summary>Thrown by the Unit of Work when the database refuses a duplicate (a unique constraint), e.g. the same OperationId twice.</summary>
public sealed class UniqueConstraintException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Coordinates one atomic save. Repositories only stage changes; nothing is written until SaveChangesAsync, so a workflow that
/// must be atomic (for example: save the final work update, the summary and the Completed status) has ONE save.
/// </summary>
public interface IUnitOfWork
{
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}

public interface IServiceCategoryRepository
{
    Task<ServiceCategory?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Names are unique ignoring case. <paramref name="exceptId"/> excludes the category being edited.</summary>
    Task<bool> NameExistsAsync(string name, Guid? exceptId, CancellationToken cancellationToken = default);

    Task<bool> IsReferencedAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Read-only projection with the number of requests of each category (one query).</summary>
    Task<IReadOnlyList<CategoryDto>> ListAsync(bool activeOnly, CancellationToken cancellationToken = default);

    Task AddAsync(ServiceCategory category, CancellationToken cancellationToken = default);

    void Remove(ServiceCategory category);
}

public interface ITechnicianRepository
{
    /// <summary>Tracked entity with its skills loaded (Include + ThenInclude), for editing.</summary>
    Task<TechnicianProfile?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    Task<TechnicianProfile?> GetByUserIdAsync(string userId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<TechnicianDto>> SearchAsync(string? name, Guid? categoryId, bool? isAvailable, CancellationToken cancellationToken = default);

    Task<TechnicianDto?> GetDtoAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Available technicians who have the skill for this category.</summary>
    Task<IReadOnlyList<TechnicianOptionDto>> ListEligibleAsync(Guid categoryId, CancellationToken cancellationToken = default);

    Task<int> CountCategoriesAsync(IEnumerable<Guid> categoryIds, CancellationToken cancellationToken = default);
}

/// <summary>The write side of requests: tracked entities for the status workflow.</summary>
public interface IMaintenanceRequestRepository
{
    /// <summary>The request with its work updates, tracked, for a state change.</summary>
    Task<MaintenanceRequest?> GetForUpdateAsync(Guid id, CancellationToken cancellationToken = default);

    Task AddAsync(MaintenanceRequest request, CancellationToken cancellationToken = default);
}

/// <summary>Which requests a user may see: a resident their own, a technician those assigned to them, a coordinator all.</summary>
public sealed record RequestScope(string Role, string UserId, Guid? TechnicianId)
{
    public bool SeesAll => Role == Roles.Coordinator;
}

/// <summary>The read side of requests: AsNoTracking DTO projections (no entities leave the repository).</summary>
public interface IRequestQueries
{
    Task<IReadOnlyList<RequestSummaryDto>> SearchAsync(RequestScope scope, RequestQuery query, CancellationToken cancellationToken = default);

    Task<RequestDetailDto?> GetDetailAsync(Guid id, CancellationToken cancellationToken = default);

    Task<RequestAccessInfo?> GetAccessInfoAsync(Guid id, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CountDto>> CountByStatusAsync(RequestScope scope, CancellationToken cancellationToken = default);

    /// <summary>Counts by status and category, each technician's completed-request count and minutes, computed by LINQ in the database.</summary>
    Task<ReportDto> BuildReportAsync(CancellationToken cancellationToken = default);
}

public interface IProcessedOperationRepository
{
    Task<ProcessedOperation?> FindAsync(Guid operationId, CancellationToken cancellationToken = default);

    Task AddAsync(ProcessedOperation operation, CancellationToken cancellationToken = default);
}

public interface IRefreshTokenRepository
{
    Task AddAsync(RefreshToken token, CancellationToken cancellationToken = default);

    /// <summary>Atomically marks an active token as used. Returns the owner's user id, or null if it is unknown, used, revoked or expired.</summary>
    Task<string?> TryConsumeAsync(string tokenHash, DateTime nowUtc, CancellationToken cancellationToken = default);
}

/// <summary>A signed-in user as the application layer sees them (no password, no hash).</summary>
public sealed record UserInfo(string Id, string Email, string DisplayName, string Role);

/// <summary>ASP.NET Core Identity, behind an interface so the application layer does not depend on it.</summary>
public interface IIdentityGateway
{
    /// <summary>Creates an account with the Resident role. There is deliberately no way to ask for another role.</summary>
    Task<Result<UserInfo>> CreateResidentAsync(string email, string password, string? displayName, CancellationToken cancellationToken = default);

    /// <summary>Checks the password (and the lockout) and returns the user, or an Unauthorized failure with a safe message.</summary>
    Task<Result<UserInfo>> CheckCredentialsAsync(string email, string password, CancellationToken cancellationToken = default);

    Task<UserInfo?> GetUserAsync(string userId, CancellationToken cancellationToken = default);
}

/// <summary>Creates the short-lived signed access token (JWT).</summary>
public interface IAccessTokenIssuer
{
    (string Token, DateTime ExpiresUtc) Create(UserInfo user);
}

// ------------------------------------------------------------------------------------------------ assistant (extended features)

public interface IConversationRepository
{
    /// <summary>The conversation, ONLY if it belongs to this owner (otherwise null: another user's conversation looks like a missing one).</summary>
    Task<FixItHub.Domain.Entities.Conversation?> GetOwnedAsync(Guid id, string ownerUserId, bool includeMessages, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<FixItHub.Application.Assistant.ConversationDto>> ListAsync(string ownerUserId, CancellationToken cancellationToken = default);

    Task AddAsync(FixItHub.Domain.Entities.Conversation conversation, CancellationToken cancellationToken = default);

    Task AddMessageAsync(FixItHub.Domain.Entities.ChatMessage message, CancellationToken cancellationToken = default);

    void Remove(FixItHub.Domain.Entities.Conversation conversation);
}

public interface IKnowledgeRepository
{
    Task<IReadOnlyList<FixItHub.Domain.Entities.KnowledgeEntry>> ListAsync(CancellationToken cancellationToken = default);
}
