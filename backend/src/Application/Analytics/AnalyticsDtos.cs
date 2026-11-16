using Application.Deduplication;

namespace Application.Analytics;

public sealed record SkillDemandDto(string SkillName, int JobCount);

/// <summary>
/// Round 24: type-aware skill demand. Every percentage carries the active-listing
/// denominator and the number of listings with at least one extracted skill, so
/// the chart can show extraction coverage instead of implying a full census.
/// </summary>
public sealed record RankedSkillDemandDto(
    string SkillName,
    int JobCount,
    decimal PercentOfActiveListings,
    decimal PercentOfListingsWithSkills);

public sealed record SkillTypeDemandDto(
    string Type,
    int ListingDenominator,
    int ListingsWithExtractedSkills,
    decimal ExtractionCoveragePercent,
    IReadOnlyList<RankedSkillDemandDto> Skills);

public sealed record SkillDemandByTypeDto(
    DateTime GeneratedAtUtc,
    string TaxonomyVersion,
    int ActiveListings,
    int ListingsWithExtractedSkills,
    decimal ExtractionCoveragePercent,
    string DenominatorBasis,
    IReadOnlyList<SkillTypeDemandDto> Types);

public sealed record JobsByRegionDto(string Region, int JobCount);

/// <summary>
/// An explicit reporting interval: inclusive UTC start, exclusive UTC end, plus
/// the Pacific/Auckland local dates it was derived from.
/// </summary>
public sealed record MetricIntervalDto(
    DateTime StartUtc,
    DateTime EndUtc,
    string StartLocalDate,
    string EndLocalDateExclusive,
    int Days,
    string Label,
    bool IsPartial);

/// <summary>
/// Change against the equal-duration previous period. A null
/// <see cref="Previous"/> means no comparable history exists and no percentage
/// is shown; a zero previous value yields the absolute change only.
/// </summary>
public sealed record ChangeDto(
    int Current,
    int? Previous,
    int? AbsoluteChange,
    decimal? PercentChange,
    bool ComparisonAvailable,
    bool NoPriorBaseline,
    string? Note);

public sealed record SalarySummaryDto(
    decimal? MedianAnnualNzd,
    int EligibleCount,
    int CohortCount,
    decimal CoveragePercent,
    int QuestionableCount,
    bool Suppressed,
    bool SmallSample,
    bool Deduplicated,
    IReadOnlyDictionary<string, int> Exclusions,
    string Currency,
    string PayPeriod,
    string Basis);

public sealed record EmployerSummaryDto(
    int IdentifiableEmployers,
    int ListingsWithEmployer,
    int ListingsWithoutEmployer,
    decimal CoveragePercent,
    int AgencyOnlyListings,
    int DirectEmployerListings,
    int AgencyAdvertisedListings,
    int BoardAdvertisedListings,
    int CanonicalEmployers,
    int AgencyCanonicals,
    int DirectEmployerCanonicals,
    int UnmatchedEmployerNames);

public sealed record DataStatusDto(
    string State,
    DateTime? LastSuccessfulUpdateUtc,
    DateTime? NewestListingSeenUtc,
    int EnabledSources,
    int EnabledSourcesWithRecentSuccess,
    string Message);

/// <summary>
/// One Pacific/Auckland calendar day in the daily discovery series. Today is a
/// partial "to date" bucket and is never extrapolated.
/// </summary>
public sealed record DailyDiscoveryDto(
    string Date,
    int Discovered,
    int Posted,
    bool IsPartial);

/// <summary>
/// The dashboard summary metric. Every field carries the cohort, interval and
/// date basis it was computed from so cards can never claim a different scope
/// from the charts or the freshness panel.
/// </summary>
public sealed record OverviewDto(
    DateTime GeneratedAtUtc,
    int ActiveListings,
    int PostedDateKnown,
    int PostedDateMissing,
    ChangeDto NewlyDiscovered,
    ChangeDto NewlyPosted,
    SalarySummaryDto Salary,
    EmployerSummaryDto Employers,
    DataStatusDto DataStatus,
    string? MostActiveRegion,
    string? MostRequestedSkill,
    MetricIntervalDto Interval,
    IReadOnlyList<DailyDiscoveryDto> DailyDiscovery,
    int? UniqueVacancies,
    DeduplicationSummaryDto Deduplication,
    string DiscoveryBasis);

public sealed record FreshnessWindowDto(
    int Days,
    MetricIntervalDto Interval,
    int NewlyPosted,
    int PreviousNewlyPosted,
    int NewlyDiscovered,
    int PreviousNewlyDiscovered,
    int PostedDateKnown,
    int PostedDateMissing,
    bool ComparisonAvailable);

public sealed record FreshnessDto(
    int TotalActiveJobs,
    DateTime GeneratedAtUtc,
    DataStatusDto DataStatus,
    IReadOnlyList<FreshnessWindowDto> Windows,
    int? UniqueVacancies,
    DeduplicationSummaryDto Deduplication,
    string DiscoveryBasis);
