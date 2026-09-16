using Microsoft.EntityFrameworkCore;
using UniversalAIWorkbench.Application.Persistence;
using UniversalAIWorkbench.Domain.Entities;

namespace UniversalAIWorkbench.Infrastructure.Persistence;

public sealed class WorkbenchDbContext : DbContext
{
    private readonly ITenantProvider _tenantProvider;

    public WorkbenchDbContext(DbContextOptions<WorkbenchDbContext> options, ITenantProvider tenantProvider)
        : base(options) => _tenantProvider = tenantProvider;

    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OrderLine> OrderLines => Set<OrderLine>();
    public DbSet<Incident> Incidents => Set<Incident>();
    public DbSet<Document> Documents => Set<Document>();
    public DbSet<DocumentVersion> DocumentVersions => Set<DocumentVersion>();
    public DbSet<WorkflowExecution> WorkflowExecutions => Set<WorkflowExecution>();
    public DbSet<WorkflowStep> WorkflowSteps => Set<WorkflowStep>();
    public DbSet<Approval> Approvals => Set<Approval>();
    public DbSet<ApprovalVote> ApprovalVotes => Set<ApprovalVote>();
    public DbSet<AuditRecord> AuditRecords => Set<AuditRecord>();
    public DbSet<TokenUsageRecord> TokenUsage => Set<TokenUsageRecord>();
    public DbSet<CapabilityPolicyRecord> CapabilityPolicies => Set<CapabilityPolicyRecord>();
    public DbSet<Conversation> Conversations => Set<Conversation>();
    public DbSet<ConversationMessage> ConversationMessages => Set<ConversationMessage>();
    public DbSet<ExecutionTraceEntry> ExecutionTraces => Set<ExecutionTraceEntry>();
    public DbSet<Domain.Entities.Memory> Memories => Set<Domain.Entities.Memory>();
    public DbSet<DocumentChunkIndex> DocumentChunkIndex => Set<DocumentChunkIndex>();
    public DbSet<EvaluationRun> EvaluationRuns => Set<EvaluationRun>();
    public DbSet<EvaluationResult> EvaluationResults => Set<EvaluationResult>();
    public DbSet<RunFeedback> RunFeedback => Set<RunFeedback>();
    public DbSet<RunEvent> RunEvents => Set<RunEvent>();
    public DbSet<RunCheckpoint> RunCheckpoints => Set<RunCheckpoint>();
    public DbSet<CapabilityExecution> CapabilityExecutions => Set<CapabilityExecution>();
    public DbSet<Schedule> Schedules => Set<Schedule>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        ConfigureCustomers(builder);
        ConfigureOrders(builder);
        ConfigureIncidents(builder);
        ConfigureDocuments(builder);
        ConfigureWorkflows(builder);
        ConfigureAudit(builder);
        ConfigureQuotas(builder);
        ConfigureCapabilityPolicies(builder);
        ConfigureConversations(builder);
        ConfigureTraces(builder);
        ConfigureWorkflowQueueing(builder);
        ConfigureCapabilityExecutions(builder);

        base.OnModelCreating(builder);
    }

    /// <summary>
    /// Stamps UpdatedAt centrally so no call site can forget it, which would otherwise make
    /// "what changed recently" queries quietly wrong.
    /// </summary>
    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        foreach (var entry in ChangeTracker.Entries<TenantEntity>())
        {
            if (entry.State is EntityState.Added or EntityState.Modified)
            {
                entry.Entity.UpdatedAt = DateTimeOffset.UtcNow;
            }
        }

        return base.SaveChangesAsync(cancellationToken);
    }

    private void ConfigureCustomers(ModelBuilder builder)
    {
        builder.Entity<Customer>(entity =>
        {
            entity.Property(customer => customer.TenantId).HasMaxLength(64).IsRequired();
            entity.Property(customer => customer.Code).HasMaxLength(64).IsRequired();
            entity.Property(customer => customer.Name).HasMaxLength(256).IsRequired();
            entity.Property(customer => customer.Email).HasMaxLength(320).IsRequired();
            entity.Property(customer => customer.Region).HasMaxLength(64);

            // Uniqueness is per tenant, not global: two tenants may legitimately both have CUST-1001.
            entity.HasIndex(customer => new { customer.TenantId, customer.Code }).IsUnique();
            entity.HasIndex(customer => new { customer.TenantId, customer.Name });

            ApplyTenantConventions(entity);
        });
    }

    private void ConfigureOrders(ModelBuilder builder)
    {
        builder.Entity<Order>(entity =>
        {
            entity.Property(order => order.TenantId).HasMaxLength(64).IsRequired();
            entity.Property(order => order.Code).HasMaxLength(64).IsRequired();
            entity.Property(order => order.Currency).HasMaxLength(3).IsRequired();
            entity.Property(order => order.TrackingNumber).HasMaxLength(128);
            entity.Property(order => order.Carrier).HasMaxLength(64);
            entity.Property(order => order.TotalAmount).HasPrecision(18, 2);

            entity.HasIndex(order => new { order.TenantId, order.Code }).IsUnique();

            // Supports the two commonest access paths: a customer order history, and
            // "show me failing orders", both of which are filtered by status.
            entity.HasIndex(order => new { order.TenantId, order.CustomerId, order.Status });
            entity.HasIndex(order => new { order.TenantId, order.Status, order.PlacedAt });

            entity.HasOne(order => order.Customer)
                .WithMany(customer => customer.Orders)
                .HasForeignKey(order => order.CustomerId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasMany(order => order.Lines)
                .WithOne()
                .HasForeignKey(line => line.OrderId)
                .OnDelete(DeleteBehavior.Cascade);

            ApplyTenantConventions(entity);
        });

        builder.Entity<OrderLine>(entity =>
        {
            entity.Property(line => line.Sku).HasMaxLength(64).IsRequired();
            entity.Property(line => line.ProductName).HasMaxLength(256).IsRequired();
            entity.Property(line => line.UnitPrice).HasPrecision(18, 2);
        });
    }

    private void ConfigureIncidents(ModelBuilder builder)
    {
        builder.Entity<Incident>(entity =>
        {
            entity.Property(incident => incident.TenantId).HasMaxLength(64).IsRequired();
            entity.Property(incident => incident.Code).HasMaxLength(64).IsRequired();
            entity.Property(incident => incident.Title).HasMaxLength(256).IsRequired();
            entity.Property(incident => incident.Component).HasMaxLength(128);

            entity.HasIndex(incident => new { incident.TenantId, incident.Code }).IsUnique();
            entity.HasIndex(incident => new { incident.TenantId, incident.CustomerId, incident.DetectedAt });
            entity.HasIndex(incident => new { incident.TenantId, incident.Component, incident.DetectedAt });

            entity.HasOne(incident => incident.Customer)
                .WithMany()
                .HasForeignKey(incident => incident.CustomerId)
                .OnDelete(DeleteBehavior.SetNull);

            ApplyTenantConventions(entity);
        });
    }

    private void ConfigureDocuments(ModelBuilder builder)
    {
        builder.Entity<Document>(entity =>
        {
            entity.Property(document => document.Visibility).HasConversion<int>();
            entity.Property(document => document.AllowedRoles).HasMaxLength(512);

            entity.Property(document => document.TenantId).HasMaxLength(64).IsRequired();
            entity.Property(document => document.Name).HasMaxLength(512).IsRequired();
            entity.Property(document => document.ContentType).HasMaxLength(128).IsRequired();
            entity.Property(document => document.UploadedBy).HasMaxLength(128).IsRequired();

            entity.HasIndex(document => new { document.TenantId, document.Name });

            entity.HasMany(document => document.Versions)
                .WithOne(version => version.Document)
                .HasForeignKey(version => version.DocumentId)
                .OnDelete(DeleteBehavior.Cascade);

            ApplyTenantConventions(entity);
        });

        builder.Entity<DocumentVersion>(entity =>
        {
            entity.Property(version => version.TenantId).HasMaxLength(64).IsRequired();
            entity.Property(version => version.Hash).HasMaxLength(128).IsRequired();
            entity.Property(version => version.StorageUri).HasMaxLength(1024).IsRequired();
            entity.Property(version => version.UploadedBy).HasMaxLength(128).IsRequired();
            entity.Property(version => version.EmbeddingVersion).HasMaxLength(32);

            entity.HasIndex(version => new { version.DocumentId, version.Version }).IsUnique();

            // Retrieval filters on the current version of a tenant, so it gets a dedicated index.
            entity.HasIndex(version => new { version.TenantId, version.IsCurrent });

            entity.HasQueryFilter(version => _tenantProvider.TenantId == null
                || version.TenantId == _tenantProvider.TenantId);
        });
    }

    private void ConfigureWorkflows(ModelBuilder builder)
    {
        builder.Entity<WorkflowExecution>(entity =>
        {
            entity.Property(execution => execution.TenantId).HasMaxLength(64).IsRequired();
            entity.Property(execution => execution.WorkflowName).HasMaxLength(128).IsRequired();
            entity.Property(execution => execution.CorrelationId).HasMaxLength(64).IsRequired();
            entity.Property(execution => execution.RequestedBy).HasMaxLength(128).IsRequired();

            entity.HasIndex(execution => new { execution.TenantId, execution.Status, execution.CreatedAt });
            entity.HasIndex(execution => execution.CorrelationId);

            entity.HasMany(execution => execution.Steps)
                .WithOne()
                .HasForeignKey(step => step.WorkflowExecutionId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasMany(execution => execution.Approvals)
                .WithOne()
                .HasForeignKey(approval => approval.WorkflowExecutionId)
                .OnDelete(DeleteBehavior.Cascade);

            ApplyTenantConventions(entity);
        });

        builder.Entity<WorkflowStep>(entity =>
        {
            entity.Property(step => step.Actor).HasMaxLength(128).IsRequired();
            entity.Property(step => step.Name).HasMaxLength(256).IsRequired();
            entity.Property(step => step.Status).HasMaxLength(32).IsRequired();
            entity.Property(step => step.Tool).HasMaxLength(128);
            entity.Property(step => step.Summary).HasMaxLength(2048);

            entity.HasIndex(step => new { step.WorkflowExecutionId, step.Sequence });
        });

        builder.Entity<Approval>(entity =>
        {
            entity.Property(approval => approval.TenantId).HasMaxLength(64).IsRequired();
            entity.Property(approval => approval.CapabilityName).HasMaxLength(128).IsRequired();
            entity.Property(approval => approval.ArgumentsHash).HasMaxLength(128).IsRequired();
            entity.Property(approval => approval.DecidedBy).HasMaxLength(128);
            entity.Property(approval => approval.RequestedBy).HasMaxLength(128).IsRequired();
            entity.Property(approval => approval.EditedBy).HasMaxLength(128);
            entity.Property(approval => approval.ApproverRole).HasMaxLength(64);

            entity.HasIndex(approval => new { approval.TenantId, approval.Status, approval.RequestedAt });

            entity.HasQueryFilter(approval => _tenantProvider.TenantId == null
                || approval.TenantId == _tenantProvider.TenantId);
        });

        builder.Entity<Schedule>(entity =>
        {
            entity.Property(schedule => schedule.Name).HasMaxLength(128).IsRequired();
            entity.Property(schedule => schedule.Cron).HasMaxLength(128).IsRequired();
            entity.Property(schedule => schedule.Target).HasMaxLength(128).IsRequired();
            entity.Property(schedule => schedule.RunAsUser).HasMaxLength(128).IsRequired();
            entity.Property(schedule => schedule.RunAsRoles).HasMaxLength(256).IsRequired();
            entity.Property(schedule => schedule.CreatedBy).HasMaxLength(128).IsRequired();

            // The sweep's only query: enabled schedules that are due. Indexed so it stays an
            // indexed range scan rather than a table scan every minute of every day.
            entity.HasIndex(schedule => new { schedule.Enabled, schedule.NextDueAt });

            ApplyTenantConventions(entity);
        });

        builder.Entity<ApprovalVote>(entity =>
        {
            entity.Property(vote => vote.TenantId).HasMaxLength(64).IsRequired();
            entity.Property(vote => vote.DecidedBy).HasMaxLength(128).IsRequired();

            // One vote per person per approval, enforced here rather than in the service. Two
            // approvals arriving at once would both pass a read-then-write check, and the second
            // approver of a two-approver refund would turn out to be the first one twice.
            entity.HasIndex(vote => new { vote.ApprovalId, vote.DecidedBy }).IsUnique();

            entity.HasQueryFilter(vote => _tenantProvider.TenantId == null
                || vote.TenantId == _tenantProvider.TenantId);
        });
    }

    private void ConfigureAudit(ModelBuilder builder)
    {
        builder.Entity<AuditRecord>(entity =>
        {
            entity.Property(record => record.CorrelationId).HasMaxLength(64).IsRequired();
            entity.Property(record => record.TenantId).HasMaxLength(64).IsRequired();
            entity.Property(record => record.UserId).HasMaxLength(128).IsRequired();
            entity.Property(record => record.Action).HasMaxLength(128).IsRequired();
            entity.Property(record => record.Resource).HasMaxLength(256);
            entity.Property(record => record.Tool).HasMaxLength(128);
            entity.Property(record => record.Result).HasMaxLength(32).IsRequired();
            entity.Property(record => record.ReasonCode).HasMaxLength(128);

            entity.HasIndex(record => new { record.TenantId, record.TimestampUtc });
            entity.HasIndex(record => record.CorrelationId);

            // Deliberately NOT tenant-filtered for reads by design: audit queries are an
            // administrative surface guarded by admin.manage, and a filter here would hide
            // cross-tenant abuse from the very people responsible for detecting it.
        });
    }

    /// <summary>
    /// Applies the two conventions every tenant entity needs: an isolation filter that cannot be
    /// forgotten at a call site, and an optimistic concurrency token.
    /// </summary>
    /// <summary>
    /// Token usage accounting.
    ///
    /// Deliberately carries no tenant query filter, unlike every other tenant-scoped table here.
    /// The filter reads the ambient tenant, and the quota check runs inside the model pipeline
    /// where that is not necessarily the tenant being asked about - a filter would silently return
    /// zero used tokens and hand out an unlimited budget. The store scopes every query by the
    /// tenant it was given instead, which is explicit and cannot be defeated by context.
    /// </summary>
    private static void ConfigureQuotas(ModelBuilder builder)
    {
        builder.Entity<TokenUsageRecord>(entity =>
        {
            // Composite key rather than a surrogate: one row per tenant, user and day is the
            // whole model, and the key states it. It also gives the upsert something to conflict
            // on.
            //
            // The user is in the key so a personal allowance can be enforced. The tenant's own
            // total is now a SUM over its users rather than one column - a few rows per tenant per
            // day, indexed by the key's leading columns, which is a cheaper read than the per-user
            // accounting is worth.
            entity.HasKey(record => new { record.TenantId, record.UserId, record.UsageDate });

            entity.Property(record => record.TenantId).HasMaxLength(64);
            entity.Property(record => record.UserId).HasMaxLength(128);
            entity.Property(record => record.Cost).HasPrecision(18, 6);
        });
    }

    /// <summary>
    /// Capability policy.
    ///
    /// No tenant query filter, for the same reason the quota table has none: this is read during
    /// authorization, where the ambient tenant is not necessarily the tenant being asked about. A
    /// filter that silently returned nothing would read as "no policy configured" and hand back
    /// unrestricted access - a filter failing open on the authorization path.
    /// The store scopes every query by the tenant it was given instead.
    /// </summary>
    private void ConfigureConversations(ModelBuilder builder)
    {
        builder.Entity<Conversation>(entity =>
        {
            entity.Property(conversation => conversation.TenantId).HasMaxLength(64).IsRequired();
            entity.Property(conversation => conversation.UserId).HasMaxLength(128).IsRequired();
            entity.Property(conversation => conversation.Title).HasMaxLength(200);

            // The only listing this serves: one user's threads, newest first. UserId leads the
            // index because a query for another user's threads should not be able to use it.
            entity.HasIndex(conversation =>
                new { conversation.TenantId, conversation.UserId, conversation.LastMessageAt });

            entity.HasMany(conversation => conversation.Messages)
                .WithOne(message => message.Conversation)
                .HasForeignKey(message => message.ConversationId)
                // Deleting a thread deletes its turns. There is nothing to keep: a message without
                // its conversation has no owner, and so no rule for who may read it.
                .OnDelete(DeleteBehavior.Cascade);

            ApplyTenantConventions(entity);
        });

        builder.Entity<ConversationMessage>(entity =>
        {
            entity.HasKey(message => message.Id);

            // Text is unbounded deliberately: a pasted document is a legitimate turn, and the
            // limit that matters is the input guardrail, which runs before anything is stored.
            entity.Property(message => message.Text).IsRequired();
            entity.Property(message => message.ModelId).HasMaxLength(128);
            entity.Property(message => message.CorrelationId).HasMaxLength(64);
            entity.Property(message => message.Role).HasConversion<int>();

            entity.HasIndex(message => new { message.ConversationId, message.Sequence }).IsUnique();

            // A message carries no TenantId of its own, so it gets its parent's filter through the
            // navigation. Without this, a direct query against the messages table would return
            // rows from every tenant - EF says so explicitly when the filter is missing, and this
            // is that warning acted on rather than suppressed.
            //
            // It does not replace the user check. Tenancy is enforced here; ownership of a thread
            // by one user inside that tenant is enforced in ConversationStore, because a query
            // filter has no way to know who is asking.
            entity.HasQueryFilter(message => _tenantProvider.TenantId == null
                || message.Conversation!.TenantId == _tenantProvider.TenantId);
        });
    }

    private static void ConfigureWorkflowQueueing(ModelBuilder builder)
    {
        builder.Entity<WorkflowExecution>(entity =>
        {
            entity.Property(run => run.ClaimedBy).HasMaxLength(200);
            entity.Property(run => run.RequestedByRoles).HasMaxLength(512);

            // The claim query's index. It filters on status and lease expiry and orders by age, and
            // without it every poll by every worker is a sequential scan of the whole history of
            // runs - which grows for ever while the runnable set stays tiny.
            entity.HasIndex(run => new { run.Status, run.LeaseExpiresAt, run.CreatedAt });
        });
    }

    private void ConfigureCapabilityExecutions(ModelBuilder builder)
    {
        builder.Entity<CapabilityExecution>(entity =>
        {
            entity.HasKey(record => record.Id);

            entity.Property(record => record.TenantId).HasMaxLength(64).IsRequired();
            entity.Property(record => record.CapabilityName).HasMaxLength(128).IsRequired();
            entity.Property(record => record.ArgumentsHash).HasMaxLength(128).IsRequired();

            // The index IS the mechanism, not an optimisation. Two workers briefly overlapping on
            // one run both check, both find nothing, and both try to record; the database decides
            // which wins. Without the uniqueness this is a check-then-act race that surfaces as a
            // duplicated write under exactly the conditions it exists to prevent.
            entity.HasIndex(record => new
                {
                    record.WorkflowExecutionId,
                    record.CapabilityName,
                    record.ArgumentsHash
                })
                .IsUnique();

            entity.HasQueryFilter(record => _tenantProvider.TenantId == null
                || record.TenantId == _tenantProvider.TenantId);
        });
    }

    private void ConfigureTraces(ModelBuilder builder)
    {
        builder.Entity<Domain.Entities.Memory>(entity =>
        {
            entity.HasKey(record => record.Id);

            entity.Property(record => record.TenantId).HasMaxLength(64).IsRequired();
            entity.Property(record => record.UserId).HasMaxLength(256).IsRequired();
            entity.Property(record => record.AgentName).HasMaxLength(64);
            entity.Property(record => record.Content).HasMaxLength(2_000).IsRequired();
            entity.Property(record => record.Scope).HasConversion<int>();
            entity.Property(record => record.Kind).HasConversion<int>();

            // The recall path: this tenant, this user, not expired. The index matches the query
            // that runs on every chat turn when memory is on.
            entity.HasIndex(record => new { record.TenantId, record.UserId, record.ExpiresAt });

            // The retention sweep deletes by expiry across tenants.
            entity.HasIndex(record => record.ExpiresAt);

            entity.HasQueryFilter(record => _tenantProvider.TenantId == null
                || record.TenantId == _tenantProvider.TenantId);
        });

        builder.Entity<DocumentChunkIndex>(entity =>
        {
            entity.HasKey(chunk => chunk.Id);

            entity.Property(chunk => chunk.TenantId).HasMaxLength(64).IsRequired();
            entity.Property(chunk => chunk.ChunkKey).HasMaxLength(128).IsRequired();
            entity.Property(chunk => chunk.DocumentName).HasMaxLength(512).IsRequired();
            entity.Property(chunk => chunk.EmbeddingVersion).HasMaxLength(32).IsRequired();
            entity.Property(chunk => chunk.Content).IsRequired();
            entity.Property(chunk => chunk.SourceUri).HasMaxLength(1_024);
            entity.Property(chunk => chunk.Visibility).HasConversion<int>();

            // The filter every search applies before it matches anything.
            entity.HasIndex(chunk => new
            {
                chunk.TenantId, chunk.EmbeddingVersion, chunk.IsCurrent
            });

            // Re-index and supersede both work a document version at a time.
            entity.HasIndex(chunk => new { chunk.DocumentId, chunk.DocumentVersionNumber });

            entity.HasQueryFilter(chunk => _tenantProvider.TenantId == null
                || chunk.TenantId == _tenantProvider.TenantId);
        });

        builder.Entity<EvaluationRun>(entity =>
        {
            entity.HasKey(run => run.Id);

            entity.Property(run => run.TenantId).HasMaxLength(64).IsRequired();
            entity.Property(run => run.Dataset).HasMaxLength(64).IsRequired();
            entity.Property(run => run.Subject).HasMaxLength(128).IsRequired();
            entity.Property(run => run.SubjectVersion).HasMaxLength(32);
            entity.Property(run => run.PromptHash).HasMaxLength(64);
            entity.Property(run => run.EmbeddingVersion).HasMaxLength(32);
            entity.Property(run => run.StartedBy).HasMaxLength(256).IsRequired();

            // The read path: the recent history of one dataset, newest first.
            entity.HasIndex(run => new { run.TenantId, run.Dataset, run.CreatedAt });

            entity.HasMany(run => run.Results)
                .WithOne()
                .HasForeignKey(result => result.EvaluationRunId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasQueryFilter(run => _tenantProvider.TenantId == null
                || run.TenantId == _tenantProvider.TenantId);
        });

        builder.Entity<EvaluationResult>(entity =>
        {
            entity.HasKey(result => result.Id);

            entity.Property(result => result.CaseId).HasMaxLength(128).IsRequired();

            // Comparing two runs reads every result of each, by run.
            entity.HasIndex(result => new { result.EvaluationRunId, result.CaseId });

            // No tenant filter of its own. A result belongs to a run and is only ever reached
            // through one, so filtering it separately would be a second rule that could disagree
            // with the first.
        });

        builder.Entity<RunFeedback>(entity =>
        {
            entity.HasKey(feedback => feedback.Id);

            entity.Property(feedback => feedback.TenantId).HasMaxLength(64).IsRequired();
            entity.Property(feedback => feedback.UserId).HasMaxLength(256).IsRequired();
            entity.Property(feedback => feedback.Reason).HasMaxLength(2_000);

            // One person's verdict per run. A second submission replaces rather than accumulates,
            // which is enforced here so "I changed my mind" does not become two contradictory
            // opinions from the same person.
            entity.HasIndex(feedback => new { feedback.WorkflowExecutionId, feedback.UserId })
                .IsUnique();

            entity.HasOne<WorkflowExecution>()
                .WithMany()
                .HasForeignKey(feedback => feedback.WorkflowExecutionId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasQueryFilter(feedback => _tenantProvider.TenantId == null
                || feedback.TenantId == _tenantProvider.TenantId);
        });

        builder.Entity<RunEvent>(entity =>
        {
            entity.HasKey(record => record.Id);

            entity.Property(record => record.TenantId).HasMaxLength(64).IsRequired();
            entity.Property(record => record.Name).HasMaxLength(256);
            entity.Property(record => record.TraceCorrelationId).HasMaxLength(64);
            entity.Property(record => record.Type).HasConversion<int>();

            // Unique per run. Two events claiming position 4 would make the stream's cursor
            // ambiguous, and a reconnecting client would either replay one twice or skip one -
            // which is exactly the bug that made parallel workflow steps share a number.
            entity.HasIndex(record => new { record.WorkflowExecutionId, record.Sequence }).IsUnique();

            entity.HasOne<WorkflowExecution>()
                .WithMany()
                .HasForeignKey(record => record.WorkflowExecutionId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasQueryFilter(record => _tenantProvider.TenantId == null
                || record.TenantId == _tenantProvider.TenantId);
        });

        builder.Entity<RunCheckpoint>(entity =>
        {
            entity.HasKey(record => record.Id);

            entity.Property(record => record.TenantId).HasMaxLength(64).IsRequired();
            entity.Property(record => record.State).IsRequired();

            // One per run, replaced as it advances. A unique index rather than a convention,
            // because two checkpoints for one run would mean a resume had to guess which was
            // current - and guessing wrong repeats work that already happened.
            entity.HasIndex(record => record.WorkflowExecutionId).IsUnique();

            entity.HasOne<WorkflowExecution>()
                .WithMany()
                .HasForeignKey(record => record.WorkflowExecutionId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasQueryFilter(record => _tenantProvider.TenantId == null
                || record.TenantId == _tenantProvider.TenantId);
        });

        builder.Entity<ExecutionTraceEntry>(entity =>
        {
            entity.HasKey(trace => trace.Id);

            entity.Property(trace => trace.TenantId).HasMaxLength(64).IsRequired();
            entity.Property(trace => trace.CorrelationId).HasMaxLength(64).IsRequired();
            entity.Property(trace => trace.Name).HasMaxLength(256).IsRequired();
            entity.Property(trace => trace.Status).HasMaxLength(32).IsRequired();
            entity.Property(trace => trace.ReasonCode).HasMaxLength(128);
            entity.Property(trace => trace.Kind).HasConversion<int>();

            // The one read path: every step of one request, in order.
            entity.HasIndex(trace => new { trace.CorrelationId, trace.Sequence });

            // The retention sweep deletes by expiry, and does so across tenants.
            entity.HasIndex(trace => trace.ExpiresAt);

            // Not a TenantEntity - it has no optimistic concurrency token and is never updated -
            // but it still carries a tenant, so it still gets the filter. A trace holds arguments
            // and results, which makes it the last table that should be readable across tenants.
            entity.HasQueryFilter(trace => _tenantProvider.TenantId == null
                || trace.TenantId == _tenantProvider.TenantId);
        });
    }

    private static void ConfigureCapabilityPolicies(ModelBuilder builder)
    {
        builder.Entity<CapabilityPolicyRecord>(entity =>
        {
            entity.HasKey(record => new { record.TenantId, record.CapabilityName });
            entity.Property(record => record.TenantId).HasMaxLength(64);
            entity.Property(record => record.CapabilityName).HasMaxLength(128);
            entity.Property(record => record.AllowedRoles).HasMaxLength(512);

            // Unbounded deliberately. A length cap here would truncate a rule set into malformed
            // JSON on save - a policy that silently stops parsing is worse than one that is large.
            entity.Property(record => record.RulesJson);
            entity.Property(record => record.UpdatedBy).HasMaxLength(256);
        });
    }

    private void ApplyTenantConventions<TEntity>(
        Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<TEntity> entity)
        where TEntity : TenantEntity
    {
        entity.HasQueryFilter(record => _tenantProvider.TenantId == null
            || record.TenantId == _tenantProvider.TenantId);

        // xmin is the PostgreSQL system column holding the row version; using it avoids adding a
        // column of our own and is updated by the database on every write.
        entity.Property(record => record.Version).IsRowVersion().HasColumnName("xmin");
    }
}
