using FixItHub.Application.Abstractions;
using FixItHub.Application.Models;
using FixItHub.Domain.Common;
using FixItHub.Domain.Entities;
using FixItHub.Domain.Enums;
using FixItHub.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FixItHub.Infrastructure.Repositories;

/// <summary>
/// The Unit of Work. It is the one place that calls SaveChangesAsync, so a workflow that must be atomic has exactly one save.
/// A duplicate-key error from SQL Server is translated into the application's own <see cref="UniqueConstraintException"/>.
/// </summary>
public sealed class UnitOfWork(FixItHubDbContext db) : IUnitOfWork
{
    public async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            throw new UniqueConstraintException("A unique constraint was violated.", ex);
        }
    }

    // PostgreSQL reports SQLSTATE 23505; SQLite (used by the automated tests) reports a constraint error. Both are matched by their error code
    // without referencing the provider packages from this class.
    private static bool IsUniqueViolation(DbUpdateException ex) => ex.InnerException switch
    {
        Npgsql.PostgresException pg => pg.SqlState == "23505",
        Microsoft.Data.Sqlite.SqliteException sqlite => sqlite.SqliteErrorCode == 19 && sqlite.Message.Contains("UNIQUE", StringComparison.OrdinalIgnoreCase),
        _ => false,
    };
}

public sealed class ServiceCategoryRepository(FixItHubDbContext db) : IServiceCategoryRepository
{
    public Task<ServiceCategory?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.Categories.FirstOrDefaultAsync(c => c.Id == id, cancellationToken);

    public Task<bool> NameExistsAsync(string name, Guid? exceptId, CancellationToken cancellationToken = default) =>
        db.Categories.AnyAsync(c => c.Name.ToLower() == name.ToLower() && (exceptId == null || c.Id != exceptId), cancellationToken);

    public Task<bool> IsReferencedAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.Requests.AnyAsync(r => r.CategoryId == id, cancellationToken);

    public async Task<IReadOnlyList<CategoryDto>> ListAsync(bool activeOnly, CancellationToken cancellationToken = default) =>
        await db.Categories.AsNoTracking()
            .Where(c => !activeOnly || c.IsActive)
            .OrderBy(c => c.Name)
            .Select(c => new CategoryDto(c.Id, c.Name, c.Description, c.IsActive, c.Requests.Count))
            .ToListAsync(cancellationToken);

    public async Task AddAsync(ServiceCategory category, CancellationToken cancellationToken = default) =>
        await db.Categories.AddAsync(category, cancellationToken);

    public void Remove(ServiceCategory category) => db.Categories.Remove(category);
}

public sealed class TechnicianRepository(FixItHubDbContext db) : ITechnicianRepository
{
    /// <summary>
    /// Eager loading: ONE query loads the technician, the join rows and each join row's category (Include + ThenInclude), instead of a
    /// separate query for every related row (the "N+1" problem).
    /// </summary>
    public Task<TechnicianProfile?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.Technicians
            .Include(t => t.TechnicianCategories)
            .ThenInclude(link => link.ServiceCategory)
            .FirstOrDefaultAsync(t => t.Id == id, cancellationToken);

    public Task<TechnicianProfile?> GetByUserIdAsync(string userId, CancellationToken cancellationToken = default) =>
        db.Technicians.FirstOrDefaultAsync(t => t.UserId == userId, cancellationToken);

    public async Task<IReadOnlyList<TechnicianDto>> SearchAsync(
        string? name, Guid? categoryId, bool? isAvailable, CancellationToken cancellationToken = default) =>
        await Project(db.Technicians.AsNoTracking()
                .Where(t => string.IsNullOrEmpty(name) || t.DisplayName.ToLower().Contains(name.ToLower()))
                .Where(t => categoryId == null || t.TechnicianCategories.Any(link => link.ServiceCategoryId == categoryId))
                .Where(t => isAvailable == null || t.IsAvailable == isAvailable))
            .ToListAsync(cancellationToken);

    public Task<TechnicianDto?> GetDtoAsync(Guid id, CancellationToken cancellationToken = default) =>
        Project(db.Technicians.AsNoTracking().Where(t => t.Id == id)).FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<TechnicianOptionDto>> ListEligibleAsync(Guid categoryId, CancellationToken cancellationToken = default) =>
        await db.Technicians.AsNoTracking()
            .Where(t => t.IsAvailable && t.TechnicianCategories.Any(link => link.ServiceCategoryId == categoryId))
            .OrderBy(t => t.DisplayName)
            .Select(t => new TechnicianOptionDto(t.Id, t.DisplayName, t.PhoneNumber))
            .ToListAsync(cancellationToken);

    public Task<int> CountCategoriesAsync(IEnumerable<Guid> categoryIds, CancellationToken cancellationToken = default)
    {
        var ids = categoryIds.ToList();
        return db.Categories.CountAsync(c => ids.Contains(c.Id), cancellationToken);
    }

    // One projection query: the technician, the e-mail from Identity, and the skill names, with no per-row queries.
    private IQueryable<TechnicianDto> Project(IQueryable<TechnicianProfile> source) =>
        source.OrderBy(t => t.DisplayName).Select(t => new TechnicianDto(
            t.Id,
            t.DisplayName,
            db.Users.Where(u => u.Id == t.UserId).Select(u => u.Email).FirstOrDefault() ?? string.Empty,
            t.PhoneNumber,
            t.IsAvailable,
            t.TechnicianCategories.OrderBy(link => link.ServiceCategory!.Name)
                .Select(link => new CategoryRefDto(link.ServiceCategoryId, link.ServiceCategory!.Name)).ToList()));
}

public sealed class MaintenanceRequestRepository(FixItHubDbContext db) : IMaintenanceRequestRepository
{
    public Task<MaintenanceRequest?> GetForUpdateAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.Requests.Include(r => r.WorkUpdates).FirstOrDefaultAsync(r => r.Id == id, cancellationToken);

    public async Task AddAsync(MaintenanceRequest request, CancellationToken cancellationToken = default) =>
        await db.Requests.AddAsync(request, cancellationToken);
}

/// <summary>The read side: every method returns DTO projections, built by the database, with AsNoTracking (nothing is change-tracked).</summary>
public sealed class RequestQueries(FixItHubDbContext db) : IRequestQueries
{
    public async Task<IReadOnlyList<RequestSummaryDto>> SearchAsync(RequestScope scope, RequestQuery query, CancellationToken cancellationToken = default)
    {
        var requests = InScope(scope);

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var text = query.Search.Trim().ToLowerInvariant();
            requests = requests.Where(r => r.Title.ToLower().Contains(text) || r.Location.ToLower().Contains(text));
        }

        if (query.Status is { } status)
        {
            requests = requests.Where(r => r.Status == status);
        }

        if (query.CategoryId is { } categoryId)
        {
            requests = requests.Where(r => r.CategoryId == categoryId);
        }

        if (query.Priority is { } priority)
        {
            requests = requests.Where(r => r.Priority == priority);
        }

        return await requests
            .OrderByDescending(r => r.CreatedAtUtc)
            .Select(r => new RequestSummaryDto(
                r.Id, r.Title, r.Location, r.CategoryId, r.Category!.Name, r.Priority, r.Status,
                db.Users.Where(u => u.Id == r.ResidentId).Select(u => u.DisplayName).FirstOrDefault() ?? string.Empty,
                r.TechnicianProfileId, r.Technician != null ? r.Technician.DisplayName : null, r.CreatedAtUtc))
            .ToListAsync(cancellationToken);
    }

    public Task<RequestDetailDto?> GetDetailAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.Requests.AsNoTracking()
            .Where(r => r.Id == id)
            .Select(r => new RequestDetailDto(
                r.Id, r.Title, r.Description, r.Location, r.CategoryId, r.Category!.Name, r.Priority, r.Status,
                db.Users.Where(u => u.Id == r.ResidentId).Select(u => u.DisplayName).FirstOrDefault() ?? string.Empty,
                r.TechnicianProfileId, r.Technician != null ? r.Technician.DisplayName : null,
                r.CreatedAtUtc, r.UpdatedAtUtc, r.AssignedAtUtc, r.StartedAtUtc, r.CompletedAtUtc, r.CompletionSummary,
                r.WorkUpdates.OrderBy(w => w.CreatedAtUtc)
                    .Select(w => new WorkUpdateDto(
                        w.Id, db.Users.Where(u => u.Id == w.AuthorId).Select(u => u.DisplayName).FirstOrDefault() ?? string.Empty,
                        w.Note, w.MinutesSpent, w.CreatedAtUtc)).ToList(),
                r.WorkUpdates.Sum(w => (int?)w.MinutesSpent) ?? 0))
            .FirstOrDefaultAsync(cancellationToken);

    public Task<RequestAccessInfo?> GetAccessInfoAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.Requests.AsNoTracking()
            .Where(r => r.Id == id)
            .Select(r => new RequestAccessInfo(
                r.Id, r.ResidentId,
                r.Technician != null ? r.Technician.UserId : null,
                r.Status))
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<CountDto>> CountByStatusAsync(RequestScope scope, CancellationToken cancellationToken = default)
    {
        var counts = await InScope(scope).GroupBy(r => r.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);

        return [.. Enum.GetValues<RequestStatus>().Select(s => new CountDto(s.ToString(), counts.FirstOrDefault(c => c.Status == s)?.Count ?? 0))];
    }

    public async Task<ReportDto> BuildReportAsync(CancellationToken cancellationToken = default)
    {
        var byStatus = await db.Requests.AsNoTracking().GroupBy(r => r.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);

        var byCategory = await db.Categories.AsNoTracking().OrderBy(c => c.Name)
            .Select(c => new CountDto(c.Name, c.Requests.Count))
            .ToListAsync(cancellationToken);

        // The completion count is defined from COMPLETED requests only. Minutes are the work updates the technician wrote.
        var technicians = await db.Technicians.AsNoTracking().OrderBy(t => t.DisplayName)
            .Select(t => new TechnicianReportRow(
                t.Id, t.DisplayName,
                t.AssignedRequests.Count(r => r.Status == RequestStatus.Completed),
                db.WorkUpdates.Where(w => w.AuthorId == t.UserId).Sum(w => (int?)w.MinutesSpent) ?? 0))
            .ToListAsync(cancellationToken);

        var totalMinutes = await db.WorkUpdates.SumAsync(w => (int?)w.MinutesSpent, cancellationToken) ?? 0;

        return new ReportDto(
            [.. Enum.GetValues<RequestStatus>().Select(s => new CountDto(s.ToString(), byStatus.FirstOrDefault(c => c.Status == s)?.Count ?? 0))],
            byCategory, technicians, totalMinutes);
    }

    private IQueryable<MaintenanceRequest> InScope(RequestScope scope)
    {
        var requests = db.Requests.AsNoTracking();
        return scope.Role switch
        {
            Roles.Coordinator => requests,
            Roles.Resident => requests.Where(r => r.ResidentId == scope.UserId),
            Roles.Technician => scope.TechnicianId is { } id ? requests.Where(r => r.TechnicianProfileId == id) : requests.Where(_ => false),
            _ => requests.Where(_ => false),
        };
    }
}

public sealed class ProcessedOperationRepository(FixItHubDbContext db) : IProcessedOperationRepository
{
    public Task<ProcessedOperation?> FindAsync(Guid operationId, CancellationToken cancellationToken = default) =>
        db.ProcessedOperations.AsNoTracking().FirstOrDefaultAsync(o => o.OperationId == operationId, cancellationToken);

    public async Task AddAsync(ProcessedOperation operation, CancellationToken cancellationToken = default) =>
        await db.ProcessedOperations.AddAsync(operation, cancellationToken);
}

public sealed class RefreshTokenRepository(FixItHubDbContext db) : IRefreshTokenRepository
{
    public async Task AddAsync(RefreshToken token, CancellationToken cancellationToken = default) =>
        await db.RefreshTokens.AddAsync(token, cancellationToken);

    /// <summary>
    /// "Use once", atomically: the UPDATE only affects a row that is still active, so if two requests race with the same token, exactly one
    /// of them gets the user id and the other gets null.
    /// </summary>
    public async Task<string?> TryConsumeAsync(string tokenHash, DateTime nowUtc, CancellationToken cancellationToken = default)
    {
        var token = await db.RefreshTokens.AsNoTracking().FirstOrDefaultAsync(t => t.TokenHash == tokenHash, cancellationToken);
        if (token is null || !token.IsActive(nowUtc))
        {
            return null;
        }

        var changed = await db.RefreshTokens
            .Where(t => t.Id == token.Id && t.RevokedUtc == null)
            .ExecuteUpdateAsync(set => set.SetProperty(t => t.RevokedUtc, nowUtc), cancellationToken);

        return changed == 1 ? token.UserId : null;
    }
}

public sealed class ConversationRepository(FixItHubDbContext db) : IConversationRepository
{
    public Task<Conversation?> GetOwnedAsync(Guid id, string ownerUserId, bool includeMessages, CancellationToken cancellationToken = default)
    {
        IQueryable<Conversation> query = db.Conversations;
        if (includeMessages)
        {
            query = query.Include(c => c.Messages);
        }

        // The owner is part of the query: another user's conversation is simply "not found".
        return query.FirstOrDefaultAsync(c => c.Id == id && c.OwnerUserId == ownerUserId, cancellationToken);
    }

    public async Task<IReadOnlyList<FixItHub.Application.Assistant.ConversationDto>> ListAsync(string ownerUserId, CancellationToken cancellationToken = default) =>
        (await db.Conversations.AsNoTracking().Where(c => c.OwnerUserId == ownerUserId).ToListAsync(cancellationToken))
            .OrderByDescending(c => c.UpdatedAtUtc)
            .Select(c => new FixItHub.Application.Assistant.ConversationDto(c.Id, c.Title, c.CreatedAtUtc, c.UpdatedAtUtc))
            .ToList();

    public async Task AddAsync(Conversation conversation, CancellationToken cancellationToken = default) =>
        await db.Conversations.AddAsync(conversation, cancellationToken);

    public async Task AddMessageAsync(ChatMessage message, CancellationToken cancellationToken = default) =>
        await db.ChatMessages.AddAsync(message, cancellationToken);

    public void Remove(Conversation conversation) => db.Conversations.Remove(conversation);
}

public sealed class KnowledgeRepository(FixItHubDbContext db) : IKnowledgeRepository
{
    public async Task<IReadOnlyList<KnowledgeEntry>> ListAsync(CancellationToken cancellationToken = default) =>
        await db.KnowledgeEntries.AsNoTracking().OrderBy(k => k.Code).ToListAsync(cancellationToken);
}
