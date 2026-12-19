using FixItHub.Application.Abstractions;
using FixItHub.Application.Caching;
using FixItHub.Application.Common;
using FixItHub.Application.Models;
using FixItHub.Domain.Common;
using FixItHub.Domain.Entities;

namespace FixItHub.Application.Services;

/// <summary>Service categories: CRUD for the Coordinator, an active-only list for everybody else.</summary>
public sealed class CategoryService(
    IServiceCategoryRepository categories,
    IUnitOfWork unitOfWork,
    ICatalogueCache cache,
    ICacheInvalidator invalidator,
    ICacheDiagnostics diagnostics,
    CachingOptions caching)
{
    /// <summary>
    /// Cache-aside: a hit is served from IMemoryCache; a miss reads the database and fills the cache for <see cref="CachingOptions.CatalogueTtl"/>.
    /// The key contains the effective filter, so the Coordinator's "all categories" list never leaks to other roles.
    /// </summary>
    public async Task<IReadOnlyList<CategoryDto>> ListAsync(CurrentUser user, bool activeOnly, CancellationToken cancellationToken = default)
    {
        // Only the coordinator may see inactive categories.
        var effectiveActiveOnly = activeOnly || !user.IsCoordinator;
        var key = CacheKeys.Catalogue(effectiveActiveOnly);

        if (await cache.GetAsync<List<CategoryDto>>(key, cancellationToken) is { } cached)
        {
            diagnostics.Record(CacheCounters.CatalogueHit);
            return cached;
        }

        diagnostics.Record(CacheCounters.CatalogueMiss);
        diagnostics.Record(CacheCounters.CatalogueDbRead);
        var fresh = (await categories.ListAsync(effectiveActiveOnly, cancellationToken)).ToList();
        await cache.SetAsync(key, fresh, caching.CatalogueTtl, cancellationToken);
        return fresh;
    }

    public async Task<Result<CategoryDto>> CreateAsync(CurrentUser user, CategoryInput input, CancellationToken cancellationToken = default)
    {
        var denied = RequireCoordinator<CategoryDto>(user);
        if (denied is not null)
        {
            return denied;
        }

        var invalid = Validate(input);
        if (invalid is not null)
        {
            return Result.Failure<CategoryDto>(invalid);
        }

        var name = input.Name.Trim();
        if (await categories.NameExistsAsync(name, null, cancellationToken))
        {
            return Result.Failure<CategoryDto>(ResultError.Conflict($"A category named '{name}' already exists (names are unique, ignoring case)."));
        }

        var category = new ServiceCategory { Name = name, Description = input.Description.Trim(), IsActive = input.IsActive };
        await categories.AddAsync(category, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await invalidator.AfterCatalogueChangeAsync(cancellationToken);
        return Result.Success(new CategoryDto(category.Id, category.Name, category.Description, category.IsActive, 0));
    }

    public async Task<Result<CategoryDto>> UpdateAsync(CurrentUser user, Guid id, CategoryInput input, CancellationToken cancellationToken = default)
    {
        var denied = RequireCoordinator<CategoryDto>(user);
        if (denied is not null)
        {
            return denied;
        }

        var invalid = Validate(input);
        if (invalid is not null)
        {
            return Result.Failure<CategoryDto>(invalid);
        }

        var category = await categories.GetByIdAsync(id, cancellationToken);
        if (category is null)
        {
            return Result.Failure<CategoryDto>(ResultError.NotFound("The category was not found."));
        }

        var name = input.Name.Trim();
        if (await categories.NameExistsAsync(name, id, cancellationToken))
        {
            return Result.Failure<CategoryDto>(ResultError.Conflict($"A category named '{name}' already exists (names are unique, ignoring case)."));
        }

        category.Name = name;
        category.Description = input.Description.Trim();
        category.IsActive = input.IsActive; // deactivating keeps the history of existing requests intact
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await invalidator.AfterCatalogueChangeAsync(cancellationToken);

        var all = await categories.ListAsync(false, cancellationToken);
        return Result.Success(all.First(c => c.Id == id));
    }

    /// <summary>A category that any request refers to cannot be deleted; deactivate it instead.</summary>
    public async Task<Result> DeleteAsync(CurrentUser user, Guid id, CancellationToken cancellationToken = default)
    {
        if (!user.IsCoordinator)
        {
            return Result.Failure(ResultError.Forbidden("Only a Coordinator can delete categories."));
        }

        var category = await categories.GetByIdAsync(id, cancellationToken);
        if (category is null)
        {
            return Result.Failure(ResultError.NotFound("The category was not found."));
        }

        if (await categories.IsReferencedAsync(id, cancellationToken))
        {
            return Result.Failure(ResultError.Conflict("This category is used by existing requests, so it cannot be deleted. Deactivate it instead."));
        }

        categories.Remove(category);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await invalidator.AfterCatalogueChangeAsync(cancellationToken);
        return Result.Success();
    }

    private static Result<T>? RequireCoordinator<T>(CurrentUser user) =>
        user.IsCoordinator ? null : Result.Failure<T>(ResultError.Forbidden("Only a Coordinator can manage categories."));

    private static ResultError? Validate(CategoryInput input)
    {
        if (string.IsNullOrWhiteSpace(input.Name))
        {
            return ResultError.Validation("The category name is required.");
        }

        if (input.Name.Trim().Length > ServiceCategory.NameMaxLength)
        {
            return ResultError.Validation($"The name can have at most {ServiceCategory.NameMaxLength} characters.");
        }

        return (input.Description ?? string.Empty).Length > ServiceCategory.DescriptionMaxLength
            ? ResultError.Validation($"The description can have at most {ServiceCategory.DescriptionMaxLength} characters.")
            : null;
    }
}

/// <summary>Technician management for the Coordinator: search/filter, edit details and skills (the many-to-many mapping).</summary>
public sealed class TechnicianService(ITechnicianRepository technicians, IUnitOfWork unitOfWork, ICacheInvalidator invalidator)
{
    public async Task<Result<IReadOnlyList<TechnicianDto>>> SearchAsync(
        CurrentUser user, string? name, Guid? categoryId, bool? isAvailable, CancellationToken cancellationToken = default) =>
        user.IsCoordinator
            ? Result.Success(await technicians.SearchAsync(name, categoryId, isAvailable, cancellationToken))
            : Result.Failure<IReadOnlyList<TechnicianDto>>(ResultError.Forbidden("Only a Coordinator can list technicians."));

    public async Task<Result<IReadOnlyList<TechnicianOptionDto>>> ListEligibleAsync(
        CurrentUser user, Guid categoryId, CancellationToken cancellationToken = default) =>
        user.IsCoordinator
            ? Result.Success(await technicians.ListEligibleAsync(categoryId, cancellationToken))
            : Result.Failure<IReadOnlyList<TechnicianOptionDto>>(ResultError.Forbidden("Only a Coordinator can assign technicians."));

    public async Task<Result<TechnicianDto>> UpdateAsync(
        CurrentUser user, Guid id, TechnicianUpdateInput input, CancellationToken cancellationToken = default)
    {
        if (!user.IsCoordinator)
        {
            return Result.Failure<TechnicianDto>(ResultError.Forbidden("Only a Coordinator can edit technicians."));
        }

        if (string.IsNullOrWhiteSpace(input.DisplayName) || input.DisplayName.Trim().Length > TechnicianProfile.NameMaxLength)
        {
            return Result.Failure<TechnicianDto>(ResultError.Validation($"The display name is required (at most {TechnicianProfile.NameMaxLength} characters)."));
        }

        if ((input.PhoneNumber ?? string.Empty).Length > TechnicianProfile.PhoneMaxLength)
        {
            return Result.Failure<TechnicianDto>(ResultError.Validation($"The phone number can have at most {TechnicianProfile.PhoneMaxLength} characters."));
        }

        var profile = await technicians.GetByIdAsync(id, cancellationToken);
        if (profile is null)
        {
            return Result.Failure<TechnicianDto>(ResultError.NotFound("The technician was not found."));
        }

        var wanted = (input.CategoryIds ?? []).Distinct().ToList(); // a pair (technician, category) can only exist once
        if (await technicians.CountCategoriesAsync(wanted, cancellationToken) != wanted.Count)
        {
            return Result.Failure<TechnicianDto>(ResultError.Validation("One or more of the selected categories do not exist."));
        }

        profile.DisplayName = input.DisplayName.Trim();
        profile.PhoneNumber = (input.PhoneNumber ?? string.Empty).Trim();
        profile.IsAvailable = input.IsAvailable;

        foreach (var link in profile.TechnicianCategories.Where(link => !wanted.Contains(link.ServiceCategoryId)).ToList())
        {
            profile.TechnicianCategories.Remove(link);
        }

        foreach (var categoryId in wanted.Where(categoryId => !profile.HasSkill(categoryId)))
        {
            profile.TechnicianCategories.Add(new TechnicianCategory { TechnicianProfileId = profile.Id, ServiceCategoryId = categoryId });
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        await invalidator.AfterTechnicianChangeAsync(cancellationToken);
        return Result.Success((await technicians.GetDtoAsync(id, cancellationToken))!);
    }
}
