using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace Application.Common;

public interface IApplicationDbContext
{
    DbSet<Job> Jobs { get; }
    DbSet<JobSkill> JobSkills { get; }
    DbSet<RawJobPage> RawJobPages { get; }
    DbSet<CrawlRun> CrawlRuns { get; }
    DbSet<JobSource> JobSources { get; }
    DbSet<ListingSnapshot> ListingSnapshots { get; }
    DbSet<ListingSnapshotRun> ListingSnapshotRuns { get; }
    DbSet<RegistryEvent> RegistryEvents { get; }
    DbSet<ClassificationReview> ClassificationReviews { get; }
    DbSet<EmployerAliasReview> EmployerAliasReviews { get; }
    DbSet<Employer> Employers { get; }
    DbSet<EmployerAlias> EmployerAliases { get; }
    DbSet<EmployerAuditEvent> EmployerAuditEvents { get; }
    DbSet<DuplicateGroup> DuplicateGroups { get; }
    DbSet<DuplicateReviewCandidate> DuplicateReviewCandidates { get; }
    DbSet<DeduplicationRun> DeduplicationRuns { get; }
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Expose the change-tracker entry for a bounded batch update. The Round 25
    /// backfill re-assigns the same string and must force the provider value to
    /// be rewritten through the gzip converter.
    /// </summary>
    EntityEntry<TEntity> Entry<TEntity>(TEntity entity) where TEntity : class;

    /// <summary>
    /// Drop tracked entities after a bounded batch. The Round 25 backfill loads
    /// large decompressed pages; keeping them tracked across batches would
    /// exhaust memory on the Pi.
    /// </summary>
    void ClearChangeTracker();
}
