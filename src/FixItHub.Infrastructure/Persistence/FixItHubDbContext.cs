using FixItHub.Domain.Entities;
using FixItHub.Domain.Enums;
using FixItHub.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace FixItHub.Infrastructure.Persistence;

/// <summary>
/// The database: ASP.NET Core Identity tables plus the FixItHub tables. Only repositories (and the Unit of Work) use this class;
/// Razor components and endpoints never touch it directly.
/// </summary>
public sealed class FixItHubDbContext(DbContextOptions<FixItHubDbContext> options)
    : IdentityDbContext<ApplicationUser, IdentityRole, string>(options)
{
    public DbSet<ServiceCategory> Categories => Set<ServiceCategory>();

    public DbSet<TechnicianProfile> Technicians => Set<TechnicianProfile>();

    public DbSet<TechnicianCategory> TechnicianCategories => Set<TechnicianCategory>();

    public DbSet<MaintenanceRequest> Requests => Set<MaintenanceRequest>();

    public DbSet<WorkUpdate> WorkUpdates => Set<WorkUpdate>();

    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    public DbSet<ProcessedOperation> ProcessedOperations => Set<ProcessedOperation>();

    public DbSet<Conversation> Conversations => Set<Conversation>();

    public DbSet<ChatMessage> ChatMessages => Set<ChatMessage>();

    public DbSet<KnowledgeEntry> KnowledgeEntries => Set<KnowledgeEntry>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);


        builder.Entity<ApplicationUser>(user => user.Property(u => u.DisplayName).HasMaxLength(TechnicianProfile.NameMaxLength));

        builder.Entity<ServiceCategory>(category =>
        {
            category.Property(c => c.Name).IsRequired().HasMaxLength(ServiceCategory.NameMaxLength);
            category.Property(c => c.Description).HasMaxLength(ServiceCategory.DescriptionMaxLength);
            // Names are unique ignoring case: the service checks it case-insensitively and this index is the last line of defence.
            category.HasIndex(c => c.Name).IsUnique();
        });

        builder.Entity<TechnicianProfile>(technician =>
        {
            technician.Property(t => t.DisplayName).IsRequired().HasMaxLength(TechnicianProfile.NameMaxLength);
            technician.Property(t => t.PhoneNumber).HasMaxLength(TechnicianProfile.PhoneMaxLength);
            technician.Property(t => t.UserId).IsRequired().HasMaxLength(450);
            technician.HasIndex(t => t.UserId).IsUnique();
            technician.HasOne<ApplicationUser>().WithMany().HasForeignKey(t => t.UserId).OnDelete(DeleteBehavior.Restrict);
        });

        // Many-to-many through an EXPLICIT join entity. The composite key makes a (technician, category) pair unique.
        builder.Entity<TechnicianCategory>(link =>
        {
            link.HasKey(l => new { l.TechnicianProfileId, l.ServiceCategoryId });
            link.HasOne(l => l.TechnicianProfile).WithMany(t => t.TechnicianCategories).HasForeignKey(l => l.TechnicianProfileId).OnDelete(DeleteBehavior.Cascade);
            link.HasOne(l => l.ServiceCategory).WithMany(c => c.TechnicianCategories).HasForeignKey(l => l.ServiceCategoryId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<MaintenanceRequest>(request =>
        {
            request.Property(r => r.Title).IsRequired().HasMaxLength(MaintenanceRequest.TitleMaxLength);
            request.Property(r => r.Description).IsRequired().HasMaxLength(MaintenanceRequest.DescriptionMaxLength);
            request.Property(r => r.Location).IsRequired().HasMaxLength(MaintenanceRequest.LocationMaxLength);
            request.Property(r => r.CompletionSummary).HasMaxLength(MaintenanceRequest.SummaryMaxLength);
            request.Property(r => r.ResidentId).IsRequired().HasMaxLength(450);
            request.Property(r => r.Status).HasConversion<string>().HasMaxLength(20);
            request.Property(r => r.Priority).HasConversion<string>().HasMaxLength(20);

            // A category with requests cannot be deleted (Restrict); the history stays intact when a category is deactivated.
            request.HasOne(r => r.Category).WithMany(c => c.Requests).HasForeignKey(r => r.CategoryId).OnDelete(DeleteBehavior.Restrict);
            request.HasOne(r => r.Technician).WithMany(t => t.AssignedRequests).HasForeignKey(r => r.TechnicianProfileId).OnDelete(DeleteBehavior.Restrict);
            request.HasOne<ApplicationUser>().WithMany().HasForeignKey(r => r.ResidentId).OnDelete(DeleteBehavior.Restrict);

            request.HasIndex(r => r.ResidentId);
            request.HasIndex(r => r.TechnicianProfileId);
            request.HasIndex(r => r.Status);
            request.HasIndex(r => r.CategoryId);
        });

        builder.Entity<WorkUpdate>(update =>
        {
            // The id is created by the application (a Guid), so EF must treat a new update that is added to a TRACKED request's collection as NEW, not as an existing row.
            update.Property(w => w.Id).ValueGeneratedNever();
            update.Property(w => w.Note).IsRequired().HasMaxLength(WorkUpdate.NoteMaxLength);
            update.Property(w => w.AuthorId).IsRequired().HasMaxLength(450);
            update.HasOne(w => w.Request).WithMany(r => r.WorkUpdates).HasForeignKey(w => w.RequestId).OnDelete(DeleteBehavior.Cascade);
            update.HasOne<ApplicationUser>().WithMany().HasForeignKey(w => w.AuthorId).OnDelete(DeleteBehavior.Restrict);
            update.HasIndex(w => w.RequestId);
        });

        builder.Entity<RefreshToken>(token =>
        {
            token.Property(t => t.UserId).IsRequired().HasMaxLength(450);
            token.Property(t => t.TokenHash).IsRequired().HasMaxLength(64);
            token.HasIndex(t => t.TokenHash).IsUnique();
            token.HasOne<ApplicationUser>().WithMany().HasForeignKey(t => t.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<ProcessedOperation>(operation =>
        {
            operation.HasKey(o => o.OperationId); // the primary key IS the unique constraint that makes replays idempotent
            operation.Property(o => o.OperationId).ValueGeneratedNever();
            operation.Property(o => o.UserId).IsRequired().HasMaxLength(450);
            operation.Property(o => o.OperationType).IsRequired().HasMaxLength(40);
            operation.Property(o => o.ResultMessage).HasMaxLength(500);
        });

        builder.Entity<Conversation>(conversation =>
        {
            conversation.Property(c => c.Id).ValueGeneratedNever();
            conversation.Property(c => c.OwnerUserId).IsRequired().HasMaxLength(450);
            conversation.Property(c => c.Title).IsRequired().HasMaxLength(Conversation.TitleMaxLength);
            conversation.HasIndex(c => new { c.OwnerUserId, c.UpdatedAtUtc });
            conversation.HasOne<ApplicationUser>().WithMany().HasForeignKey(c => c.OwnerUserId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<ChatMessage>(message =>
        {
            message.Property(m => m.Id).ValueGeneratedNever(); // the client supplies the id of a user message (retry safety)
            message.Property(m => m.Role).IsRequired().HasMaxLength(12);
            message.Property(m => m.Text).IsRequired().HasMaxLength(ChatMessage.TextMaxLength);
            message.HasOne(m => m.Conversation).WithMany(c => c.Messages).HasForeignKey(m => m.ConversationId).OnDelete(DeleteBehavior.Cascade);
            message.HasIndex(m => m.ConversationId);
        });

        builder.Entity<KnowledgeEntry>(entry =>
        {
            entry.Property(k => k.Code).IsRequired().HasMaxLength(20);
            entry.Property(k => k.Title).IsRequired().HasMaxLength(120);
            entry.Property(k => k.Body).IsRequired().HasMaxLength(1000);
            entry.Property(k => k.Keywords).HasMaxLength(300);
            entry.HasIndex(k => k.Code).IsUnique();
        });
    }
}
