using Application.Analytics;
using Application.Metrics;
using Domain.Entities;
using FluentAssertions;
using Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Application.Tests;

public sealed class AnalyticsServiceTests
{
    // 2026-10-15T00:30Z is 2026-10-15 13:30 NZDT. The 7 complete-day window is
    // [2026-10-07T11:00Z, 2026-10-14T11:00Z) and the previous window is
    // [2026-09-30T11:00Z, 2026-10-07T11:00Z).
    private static readonly DateTime Now = new(2026, 10, 15, 0, 30, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Overview_separates_posted_from_discovered_and_labels_the_interval()
    {
        await using var dbContext = CreateDbContext();
        AddJob(dbContext, "A", posted: new DateTime(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc), firstSeen: new DateTime(2026, 10, 13, 0, 0, 0, DateTimeKind.Utc));
        AddJob(dbContext, "B", posted: new DateTime(2026, 10, 10, 0, 0, 0, DateTimeKind.Utc), firstSeen: new DateTime(2026, 10, 10, 0, 0, 0, DateTimeKind.Utc));
        AddJob(dbContext, "C", posted: null, firstSeen: new DateTime(2026, 10, 13, 0, 0, 0, DateTimeKind.Utc));
        AddJob(dbContext, "D", posted: new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc), firstSeen: new DateTime(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc));
        AddJob(dbContext, "F", posted: null, firstSeen: new DateTime(2026, 10, 5, 0, 0, 0, DateTimeKind.Utc));
        AddJob(dbContext, "E", active: false, posted: new DateTime(2026, 10, 12, 0, 0, 0, DateTimeKind.Utc), firstSeen: new DateTime(2026, 10, 12, 0, 0, 0, DateTimeKind.Utc));
        await dbContext.SaveChangesAsync();

        var overview = await new AnalyticsService(dbContext, new FixedTimeProvider(Now)).GetOverviewAsync(CancellationToken.None);

        overview.ActiveListings.Should().Be(5, "the inactive listing is outside the active cohort");
        overview.NewlyDiscovered.Current.Should().Be(4, "A, B, C and the since-expired E were first seen inside the window");
        overview.NewlyPosted.Current.Should().Be(2, "B and the since-expired E have a posted date inside the window");
        overview.NewlyDiscovered.PercentChange.Should().Be(300m, "one listing was discovered in the previous window");
        overview.DiscoveryBasis.Should().Contain("since expired").And.Contain("retention window");
        (overview.PostedDateKnown + overview.PostedDateMissing).Should().Be(overview.ActiveListings,
            "posted-date coverage describes the active cohort; period discovery counts use the retained cohort");
        overview.NewlyPosted.NoPriorBaseline.Should().BeTrue("no comparable posted date exists in the previous window");
        overview.Interval.StartLocalDate.Should().Be("2026-10-08");
        overview.Interval.EndLocalDateExclusive.Should().Be("2026-10-15");
        overview.Interval.Label.Should().NotBeNullOrWhiteSpace();
        overview.Interval.IsPartial.Should().BeFalse();
    }

    [Fact]
    public async Task Overview_daily_discovery_uses_nz_days_preserves_zeros_and_flags_today_partial()
    {
        await using var dbContext = CreateDbContext();
        // 2026-10-14T13:30Z is 2026-10-15 02:30 NZDT: today's bucket, not the
        // UTC 14 Oct bucket. The posted instant 2026-10-13T13:30Z is
        // 2026-10-14 02:30 NZDT, so it belongs to yesterday's posted count.
        AddJob(
            dbContext,
            "A",
            posted: new DateTime(2026, 10, 13, 13, 30, 0, DateTimeKind.Utc),
            firstSeen: new DateTime(2026, 10, 14, 13, 30, 0, DateTimeKind.Utc));
        AddJob(
            dbContext,
            "B",
            posted: null,
            firstSeen: new DateTime(2026, 10, 13, 12, 0, 0, DateTimeKind.Utc));
        // 2026-10-01T12:00Z is 2026-10-02 01:00 NZDT: the oldest day in the series.
        AddJob(
            dbContext,
            "C",
            posted: new DateTime(2026, 10, 1, 12, 0, 0, DateTimeKind.Utc),
            firstSeen: new DateTime(2026, 10, 1, 12, 0, 0, DateTimeKind.Utc));
        await dbContext.SaveChangesAsync();

        var overview = await new AnalyticsService(dbContext, new FixedTimeProvider(Now)).GetOverviewAsync(CancellationToken.None);

        overview.DailyDiscovery.Should().HaveCount(14);
        overview.DailyDiscovery.Select(day => day.Date).Should().BeInAscendingOrder();
        overview.DailyDiscovery[0].Date.Should().Be("2026-10-02");
        overview.DailyDiscovery[^1].Date.Should().Be("2026-10-15");
        overview.DailyDiscovery[^1].IsPartial.Should().BeTrue("today is still in progress");
        overview.DailyDiscovery[^1].Discovered.Should().Be(1, "the 13:30Z discovery belongs to 15 Oct NZ");
        overview.DailyDiscovery[^1].Posted.Should().Be(0);

        var yesterday = overview.DailyDiscovery.Single(day => day.Date == "2026-10-14");
        yesterday.IsPartial.Should().BeFalse();
        yesterday.Discovered.Should().Be(1);
        yesterday.Posted.Should().Be(1, "the 13:30Z posted instant is 14 Oct NZ");

        var oldest = overview.DailyDiscovery.Single(day => day.Date == "2026-10-02");
        oldest.Discovered.Should().Be(1);
        oldest.Posted.Should().Be(1);
        overview.DailyDiscovery.Single(day => day.Date == "2026-10-12").Discovered.Should().Be(0,
            "an empty day is published as zero, never omitted");
        overview.DailyDiscovery.Should().OnlyContain(day => day.IsPartial == (day.Date == "2026-10-15"));
    }

    [Fact]
    public async Task Overview_reports_salary_sample_coverage_and_exclusions()
    {
        await using var dbContext = CreateDbContext();
        AddJob(dbContext, "A", salaryMin: 120_000m, salaryMax: 140_000m, salaryText: "$120,000 - $140,000", employmentType: "Full-time");
        AddJob(dbContext, "B", salaryMin: 150_000m, salaryMax: 170_000m, salaryText: "$150,000 - $170,000", employmentType: "Full-time");
        AddJob(dbContext, "C", salaryMin: 85m, salaryText: "$85 per hour", salaryPeriod: "Hour", employmentType: "Contract");
        AddJob(dbContext, "D"); // no salary
        await dbContext.SaveChangesAsync();

        var overview = await new AnalyticsService(dbContext, new FixedTimeProvider(Now)).GetOverviewAsync(CancellationToken.None);

        overview.Salary.EligibleCount.Should().Be(2);
        overview.Salary.CohortCount.Should().Be(4);
        overview.Salary.CoveragePercent.Should().Be(50m);
        overview.Salary.MedianAnnualNzd.Should().BeNull("fewer than five comparable observations suppresses the median");
        overview.Salary.Suppressed.Should().BeTrue();
        overview.Salary.Exclusions["non-annual"].Should().Be(1);
        overview.Salary.Exclusions["missing"].Should().Be(1);
        overview.Salary.Currency.Should().Be("NZD");
        overview.Salary.PayPeriod.Should().Be("Year");
    }

    [Fact]
    public async Task Overview_retains_the_last_dataset_and_reports_unavailable_when_every_crawl_failed()
    {
        await using var dbContext = CreateDbContext();
        AddJob(dbContext, "A");
        AddJob(dbContext, "B");
        dbContext.CrawlRuns.Add(new CrawlRun
        {
            Id = Guid.NewGuid(),
            Source = "Acme",
            Status = "Failed",
            StartedAt = Now.AddHours(-1),
            FinishedAt = Now.AddHours(-1),
            ErrorMessage = "HTTP 403"
        });
        dbContext.JobSources.Add(new JobSource
        {
            Id = Guid.NewGuid(),
            Name = "Acme",
            Method = "scrapling",
            Parser = "generic",
            Enabled = true,
            BaseUrl = "https://acme.example",
            CreatedAt = Now.AddDays(-1),
            UpdatedAt = Now.AddDays(-1)
        });
        await dbContext.SaveChangesAsync();

        var overview = await new AnalyticsService(dbContext, new FixedTimeProvider(Now)).GetOverviewAsync(CancellationToken.None);

        overview.ActiveListings.Should().Be(2, "a failed refresh must not masquerade as zero jobs");
        overview.DataStatus.State.Should().Be(nameof(DataFreshnessState.Unavailable));
        overview.DataStatus.Message.Should().Contain("zero-demand");
    }

    [Fact]
    public async Task Freshness_exposes_both_date_bases_and_declares_missing_history()
    {
        await using var dbContext = CreateDbContext();
        AddJob(dbContext, "A", posted: new DateTime(2026, 10, 13, 0, 0, 0, DateTimeKind.Utc), firstSeen: new DateTime(2026, 10, 13, 0, 0, 0, DateTimeKind.Utc));
        AddJob(dbContext, "B", posted: null, firstSeen: new DateTime(2026, 10, 12, 0, 0, 0, DateTimeKind.Utc));
        await dbContext.SaveChangesAsync();

        var freshness = await new AnalyticsService(dbContext, new FixedTimeProvider(Now)).GetFreshnessAsync(CancellationToken.None);

        freshness.TotalActiveJobs.Should().Be(2);
        var seven = freshness.Windows.Single(window => window.Days == 7);
        seven.NewlyPosted.Should().Be(1);
        seven.NewlyDiscovered.Should().Be(2);
        seven.PostedDateKnown.Should().Be(1);
        seven.PostedDateMissing.Should().Be(1);
        seven.ComparisonAvailable.Should().BeTrue();

        var fifteen = freshness.Windows.Single(window => window.Days == 15);
        fifteen.ComparisonAvailable.Should().BeFalse("the prior 15-day period predates the retention window");
    }

    [Fact]
    public async Task Failed_crawls_do_not_count_as_sources_refreshed()
    {
        await using var dbContext = CreateDbContext();
        AddJob(dbContext, "A");
        dbContext.CrawlRuns.AddRange(
            new CrawlRun
            {
                Id = Guid.NewGuid(),
                Source = "Acme",
                Status = "Completed",
                StartedAt = Now.AddDays(-5),
                FinishedAt = Now.AddDays(-5)
            },
            new CrawlRun
            {
                Id = Guid.NewGuid(),
                Source = "Acme",
                Status = "Failed",
                StartedAt = Now.AddHours(-1),
                FinishedAt = Now.AddHours(-1),
                ErrorMessage = "HTTP 403"
            },
            new CrawlRun
            {
                Id = Guid.NewGuid(),
                Source = "Beta",
                Status = "Failed",
                StartedAt = Now.AddHours(-2),
                FinishedAt = Now.AddHours(-2),
                ErrorMessage = "timeout"
            });
        dbContext.JobSources.AddRange(
            new JobSource { Id = Guid.NewGuid(), Name = "Acme", Method = "scraping", Parser = "generic", Enabled = true, BaseUrl = "https://acme.example", LastCrawledAt = Now.AddHours(-1), CreatedAt = Now, UpdatedAt = Now },
            new JobSource { Id = Guid.NewGuid(), Name = "Beta", Method = "scraping", Parser = "generic", Enabled = true, BaseUrl = "https://beta.example", LastCrawledAt = Now.AddHours(-2), CreatedAt = Now, UpdatedAt = Now });
        await dbContext.SaveChangesAsync();

        var overview = await new AnalyticsService(dbContext, new FixedTimeProvider(Now)).GetOverviewAsync(CancellationToken.None);

        overview.DataStatus.EnabledSourcesWithRecentSuccess.Should().Be(0,
            "LastCrawledAt is stamped for failed attempts and must not be used as a success timestamp");
        overview.DataStatus.State.Should().Be(nameof(DataFreshnessState.Stale));
    }

    [Fact]
    public async Task Comparable_history_uses_the_configured_retention_window()
    {
        await using var dbContext = CreateDbContext();
        AddJob(dbContext, "A");

        var defaultService = new AnalyticsService(dbContext, new FixedTimeProvider(Now));
        var longerRetention = new AnalyticsService(
            dbContext,
            new FixedTimeProvider(Now),
            lifecycleOptions: new Application.Crawling.CrawlerLifecycleOptions { RetentionDays = 35 });

        var defaultFreshness = await defaultService.GetFreshnessAsync(CancellationToken.None);
        var longerFreshness = await longerRetention.GetFreshnessAsync(CancellationToken.None);

        defaultFreshness.Windows.Single(window => window.Days == 15).ComparisonAvailable.Should().BeFalse(
            "the default 20-day window cannot cover the previous 15-day period");
        longerFreshness.Windows.Single(window => window.Days == 15).ComparisonAvailable.Should().BeTrue(
            "a configured 35-day retention window covers the previous 15-day period");
    }

    [Fact]
    public async Task Overview_marks_a_partial_dataset_when_a_source_has_not_refreshed()
    {
        await using var dbContext = CreateDbContext();
        AddJob(dbContext, "A");
        dbContext.CrawlRuns.Add(new CrawlRun
        {
            Id = Guid.NewGuid(),
            Source = "Acme",
            Status = "Completed",
            StartedAt = Now.AddHours(-2),
            FinishedAt = Now.AddHours(-2)
        });
        dbContext.JobSources.AddRange(
            new JobSource { Id = Guid.NewGuid(), Name = "Acme", Method = "scraping", Parser = "generic", Enabled = true, BaseUrl = "https://acme.example", LastCrawledAt = Now.AddHours(-2), CreatedAt = Now, UpdatedAt = Now },
            new JobSource { Id = Guid.NewGuid(), Name = "Beta", Method = "scraping", Parser = "generic", Enabled = true, BaseUrl = "https://beta.example", LastCrawledAt = Now.AddDays(-4), CreatedAt = Now, UpdatedAt = Now });
        await dbContext.SaveChangesAsync();

        var overview = await new AnalyticsService(dbContext, new FixedTimeProvider(Now)).GetOverviewAsync(CancellationToken.None);

        overview.DataStatus.State.Should().Be(nameof(DataFreshnessState.Partial));
        overview.DataStatus.EnabledSources.Should().Be(2);
        overview.DataStatus.EnabledSourcesWithRecentSuccess.Should().Be(1);
    }

    [Fact]
    public async Task Overview_separates_direct_employers_from_agency_only_listings()
    {
        await using var dbContext = CreateDbContext();
        AddJob(dbContext, "Xero", company: "Xero");
        AddJob(dbContext, "Beyond Recruitment", company: "Beyond Recruitment");
        AddJob(dbContext, "Tribe Recruitment", company: "Tau Mai");
        AddJob(dbContext, "SEEK NZ", company: null);
        dbContext.JobSources.AddRange(
            new JobSource { Id = Guid.NewGuid(), Name = "Xero", Method = "scraping", Parser = "jsonld", Category = "company", BaseUrl = "https://xero.example", CreatedAt = Now, UpdatedAt = Now },
            new JobSource { Id = Guid.NewGuid(), Name = "Beyond Recruitment", Method = "scraping", Parser = "generic", Category = "recruiter", BaseUrl = "https://beyond.example", CreatedAt = Now, UpdatedAt = Now },
            new JobSource { Id = Guid.NewGuid(), Name = "Tribe Recruitment", Method = "scraping", Parser = "generic", Category = "recruiter", BaseUrl = "https://tribe.example", CreatedAt = Now, UpdatedAt = Now },
            new JobSource { Id = Guid.NewGuid(), Name = "SEEK NZ", Method = "scraping", Parser = "seek", Category = "job-board", BaseUrl = "https://seek.example", CreatedAt = Now, UpdatedAt = Now });
        await dbContext.SaveChangesAsync();

        var overview = await new AnalyticsService(dbContext, new FixedTimeProvider(Now)).GetOverviewAsync(CancellationToken.None);

        overview.Employers.DirectEmployerListings.Should().Be(1);
        overview.Employers.AgencyAdvertisedListings.Should().Be(2);
        overview.Employers.BoardAdvertisedListings.Should().Be(1);
        overview.Employers.AgencyOnlyListings.Should().Be(1, "Beyond Recruitment advertises its own brand");
        overview.Employers.ListingsWithEmployer.Should().Be(2, "Xero and the named Tau Mai client");
        overview.Employers.ListingsWithoutEmployer.Should().Be(2);
        overview.Employers.IdentifiableEmployers.Should().Be(2);
    }

    [Fact]
    public async Task Overview_treats_an_unknown_pay_period_as_non_annual_and_breaks_skill_ties_alphabetically()
    {
        await using var dbContext = CreateDbContext();
        AddJob(dbContext, "A", salaryMin: 120_000m, salaryMax: 140_000m, salaryText: "$120,000 - $140,000", salaryPeriod: "Unknown");
        var job = dbContext.Jobs.Local.Single();
        dbContext.JobSkills.AddRange(
            new JobSkill { Id = Guid.NewGuid(), JobId = job.Id, Job = job, SkillName = "Azure" },
            new JobSkill { Id = Guid.NewGuid(), JobId = job.Id, Job = job, SkillName = "API" });
        await dbContext.SaveChangesAsync();

        var analytics = new AnalyticsService(dbContext, new FixedTimeProvider(Now));
        var overview = await analytics.GetOverviewAsync(CancellationToken.None);
        var top = await analytics.GetTopSkillsAsync(CancellationToken.None);

        overview.Salary.EligibleCount.Should().Be(0, "an unknown pay period must never be treated as annual");
        overview.Salary.Exclusions["non-annual"].Should().Be(1);
        overview.MostRequestedSkill.Should().Be("API", "equal skill counts are ordered alphabetically, like the top-skills endpoint");
        top.Select(skill => skill.SkillName).Should().Equal("API", "Azure");
    }

    [Fact]
    public async Task Skill_demand_by_type_counts_once_per_listing_and_reports_coverage_denominators()
    {
        await using var dbContext = CreateDbContext();
        AddJob(dbContext, "A");
        AddJob(dbContext, "B");
        AddJob(dbContext, "C", active: false);
        await dbContext.SaveChangesAsync();
        var jobs = dbContext.Jobs.ToDictionary(job => job.Source, job => job);
        dbContext.JobSkills.AddRange(
            new JobSkill { Id = Guid.NewGuid(), JobId = jobs["A"].Id, SkillName = "Python", SkillType = "ProgrammingLanguage" },
            new JobSkill { Id = Guid.NewGuid(), JobId = jobs["A"].Id, SkillName = "SQL", SkillType = "ProgrammingLanguage" },
            new JobSkill { Id = Guid.NewGuid(), JobId = jobs["A"].Id, SkillName = "React", SkillType = "Framework" },
            new JobSkill { Id = Guid.NewGuid(), JobId = jobs["B"].Id, SkillName = "Python", SkillType = "ProgrammingLanguage" },
            new JobSkill { Id = Guid.NewGuid(), JobId = jobs["B"].Id, SkillName = "Python", SkillType = "ProgrammingLanguage" },
            new JobSkill { Id = Guid.NewGuid(), JobId = jobs["B"].Id, SkillName = "Go", SkillType = "ProgrammingLanguage" },
            new JobSkill { Id = Guid.NewGuid(), JobId = jobs["B"].Id, SkillName = "React", SkillType = "Framework" },
            new JobSkill { Id = Guid.NewGuid(), JobId = jobs["C"].Id, SkillName = "Python", SkillType = "ProgrammingLanguage" });
        await dbContext.SaveChangesAsync();

        var demand = await new AnalyticsService(dbContext, new FixedTimeProvider(Now))
            .GetSkillDemandAsync(new[] { "ProgrammingLanguage", "Framework" }, 10, CancellationToken.None);

        demand.ActiveListings.Should().Be(2, "the inactive listing is outside the cohort");
        demand.ListingsWithExtractedSkills.Should().Be(2);
        demand.ExtractionCoveragePercent.Should().Be(100m);
        demand.TaxonomyVersion.Should().Be("2");

        var languages = demand.Types.Single(type => type.Type == "ProgrammingLanguage");
        languages.ListingDenominator.Should().Be(2);
        languages.Skills.Select(skill => skill.SkillName).Should().Equal("Python", "Go", "SQL");
        languages.Skills.Single(skill => skill.SkillName == "Python").JobCount.Should().Be(2,
            "Python is counted once per listing even when the row is duplicated");
        languages.Skills.Single(skill => skill.SkillName == "Python").PercentOfActiveListings.Should().Be(100m);
        languages.Skills.Single(skill => skill.SkillName == "SQL").PercentOfActiveListings.Should().Be(50m);

        var frameworks = demand.Types.Single(type => type.Type == "Framework");
        frameworks.Skills.Should().ContainSingle(skill => skill.SkillName == "React" && skill.JobCount == 2);
    }

    private static void AddJob(
        ApplicationDbContext dbContext,
        string source,
        bool active = true,
        DateTime? posted = null,
        DateTime? firstSeen = null,
        decimal? salaryMin = null,
        decimal? salaryMax = null,
        string? salaryText = null,
        string salaryPeriod = "Year",
        string employmentType = "Full-time",
        string? company = null)
    {
        var seen = firstSeen ?? new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc);
        dbContext.Jobs.Add(new Job
        {
            Id = Guid.NewGuid(),
            Source = source,
            Title = "Software Engineer",
            Company = company,
            Url = $"https://{source.ToLowerInvariant()}.example/jobs/{Guid.NewGuid()}",
            ContentHash = Guid.NewGuid().ToString(),
            IsActive = active,
            PostedDate = posted,
            FirstSeenAt = seen,
            LastSeenAt = Now,
            CreatedAt = seen,
            UpdatedAt = Now,
            SalaryMin = salaryMin,
            SalaryMax = salaryMax,
            SalaryText = salaryText,
            SalaryCurrency = "NZD",
            SalaryPeriod = salaryPeriod,
            EmploymentType = employmentType
        });
    }

    private static ApplicationDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        var dbContext = new ApplicationDbContext(options);
        dbContext.Database.EnsureCreated();
        return dbContext;
    }

    private sealed class FixedTimeProvider(DateTime nowUtc) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() =>
            new(DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc));
    }
}
