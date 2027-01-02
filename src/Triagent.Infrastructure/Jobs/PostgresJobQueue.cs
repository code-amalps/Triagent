using System.Data;
using System.Data.Common;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Triagent.Application.Jobs;
using Triagent.Infrastructure.Persistence;

namespace Triagent.Infrastructure.Jobs;

public sealed class PostgresJobQueue(TriagentDbContext db, TimeProvider timeProvider, IRetryDelayProvider retryDelayProvider) : IJobQueue
{
    public async Task<Guid> EnqueueAsync(Guid tenantId, string type, string payloadJson, string correlationId,
        int maxAttempts = 5, CancellationToken cancellationToken = default)
    {
        if (tenantId == Guid.Empty) throw new ArgumentException("A job tenant id is required.", nameof(tenantId));
        if (type is not ("RunExecution" or "ResumeExecution" or "ExpireApprovals" or "Other"))
            throw new ArgumentException("The job type must be RunExecution, ResumeExecution, ExpireApprovals, or Other.", nameof(type));
        if (string.IsNullOrWhiteSpace(correlationId) || correlationId.Length > 120) throw new ArgumentException("A correlation id of 1–120 characters is required.", nameof(correlationId));
        if (maxAttempts is < 1 or > 25) throw new ArgumentOutOfRangeException(nameof(maxAttempts));
        if (payloadJson.Length > 1_048_576) throw new ArgumentOutOfRangeException(nameof(payloadJson), "Job payloads must be no larger than one MiB.");
        using var payload = JsonDocument.Parse(payloadJson);
        var id = Guid.CreateVersion7();
        var connection = db.Database.GetDbConnection();
        var openedHere = await OpenAsync(connection, cancellationToken);
        try
        {
            await using var command = connection.CreateCommand();
            command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
            command.CommandText = """
                INSERT INTO job_queue (id, tenant_id, type, payload, status, run_after, attempts, max_attempts, correlation_id, created_at)
                VALUES (@id, @tenant_id, @type, CAST(@payload AS jsonb), 'Queued', @run_after, 0, @max_attempts, @correlation_id, @created_at)
                """;
            Add(command, "id", id, DbType.Guid);
            Add(command, "tenant_id", tenantId, DbType.Guid);
            Add(command, "type", type, DbType.String);
            Add(command, "payload", payload.RootElement.GetRawText(), DbType.String);
            Add(command, "run_after", timeProvider.GetUtcNow(), DbType.DateTimeOffset);
            Add(command, "max_attempts", maxAttempts, DbType.Int32);
            Add(command, "correlation_id", correlationId, DbType.String);
            Add(command, "created_at", timeProvider.GetUtcNow(), DbType.DateTimeOffset);
            await command.ExecuteNonQueryAsync(cancellationToken);
            return id;
        }
        finally { if (openedHere) await connection.CloseAsync(); }
    }

    public async Task<JobLease?> ClaimNextAsync(string workerId, TimeSpan leaseDuration, CancellationToken cancellationToken = default)
    {
        ValidateWorkerAndLease(workerId, leaseDuration);
        var now = timeProvider.GetUtcNow();
        var connection = db.Database.GetDbConnection();
        var openedHere = await OpenAsync(connection, cancellationToken);
        try
        {
            await using var command = connection.CreateCommand();
            command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
            command.CommandText = """
                WITH expired AS (
                    SELECT id FROM job_queue
                    WHERE status = 'Running' AND locked_until <= @now AND attempts >= max_attempts
                    FOR UPDATE SKIP LOCKED
                ), deadlettered AS (
                UPDATE job_queue SET status = 'DeadLetter', locked_by = NULL, locked_until = NULL,
                    last_error = COALESCE(last_error, 'LockExpired'), dead_lettered_at = @now
                WHERE id IN (SELECT id FROM expired) RETURNING id
                ), candidate AS (
                    SELECT id FROM job_queue
                    WHERE ((status = 'Queued' AND run_after <= @now)
                        OR (status = 'Running' AND locked_until <= @now AND attempts < max_attempts))
                    ORDER BY run_after, created_at, id
                    FOR UPDATE SKIP LOCKED
                    LIMIT 1
                ), claimed AS (
                UPDATE job_queue AS job SET status = 'Running', locked_by = @worker_id,
                    locked_until = @locked_until, attempts = job.attempts + 1
                FROM candidate WHERE job.id = candidate.id
                RETURNING job.id, job.tenant_id, job.type, job.payload::text, job.correlation_id,
                    job.attempts, job.max_attempts, job.locked_until, job.replay_count
                )
                SELECT id, tenant_id, type, payload, correlation_id, attempts, max_attempts, locked_until, replay_count FROM claimed;
                """;
            Add(command, "now", now, DbType.DateTimeOffset);
            Add(command, "worker_id", workerId, DbType.String);
            Add(command, "locked_until", now + leaseDuration, DbType.DateTimeOffset);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) return null;
            return new JobLease(reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetString(3),
                reader.GetString(4), reader.GetInt32(5), reader.GetInt32(6), reader.GetFieldValue<DateTimeOffset>(7), reader.GetInt32(8));
        }
        finally { if (openedHere) await connection.CloseAsync(); }
    }

    public async Task<bool> HeartbeatAsync(Guid jobId, string workerId, TimeSpan leaseDuration, CancellationToken cancellationToken = default)
    {
        ValidateWorkerAndLease(workerId, leaseDuration);
        var now = timeProvider.GetUtcNow();
        return await ExecuteOwnershipUpdateAsync("""
            UPDATE job_queue SET locked_until = @new_locked_until
            WHERE id = @id AND status = 'Running' AND locked_by = @worker_id AND locked_until > @now
            """, jobId, workerId, now, now + leaseDuration, cancellationToken) > 0;
    }

    public async Task<bool> CompleteAsync(Guid jobId, string workerId, CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow();
        return await ExecuteOwnershipUpdateAsync("""
            UPDATE job_queue SET status = 'Succeeded', completed_at = @now, locked_by = NULL, locked_until = NULL, last_error = NULL
            WHERE id = @id AND status = 'Running' AND locked_by = @worker_id AND locked_until > @now
            """, jobId, workerId, now, now, cancellationToken) > 0;
    }

    public async Task<JobFailureResult?> FailAsync(Guid jobId, string workerId, string safeErrorCode, CancellationToken cancellationToken = default)
    {
        ValidateWorker(workerId);
        if (string.IsNullOrWhiteSpace(safeErrorCode) || safeErrorCode.Length > 64 || safeErrorCode.Any(character => !(char.IsAsciiLetterOrDigit(character) || character is '_' or '-' or '.')))
            throw new ArgumentException("A safe error code may contain only ASCII letters, digits, dot, underscore, and dash.", nameof(safeErrorCode));

        var connection = db.Database.GetDbConnection();
        var openedHere = await OpenAsync(connection, cancellationToken);
        try
        {
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            await using var select = connection.CreateCommand();
            select.Transaction = transaction;
            select.CommandText = "SELECT attempts, max_attempts FROM job_queue WHERE id = @id AND status = 'Running' AND locked_by = @worker_id AND locked_until > @now FOR UPDATE";
            Add(select, "id", jobId, DbType.Guid);
            Add(select, "worker_id", workerId, DbType.String);
            Add(select, "now", timeProvider.GetUtcNow(), DbType.DateTimeOffset);
            await using var reader = await select.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
            {
                await transaction.RollbackAsync(cancellationToken);
                return null;
            }
            var attempt = reader.GetInt32(0);
            var maxAttempts = reader.GetInt32(1);
            await reader.DisposeAsync();

            var now = timeProvider.GetUtcNow();
            var deadLettered = attempt >= maxAttempts;
            var retryAt = deadLettered ? (DateTimeOffset?)null : now + retryDelayProvider.GetDelay(attempt);
            await using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE job_queue SET status = @status, run_after = COALESCE(@run_after, run_after),
                    last_error = @error_code, locked_by = NULL, locked_until = NULL,
                    dead_lettered_at = CASE WHEN @dead_lettered THEN @now ELSE NULL END
                WHERE id = @id
                """;
            Add(update, "status", deadLettered ? JobQueueStatuses.DeadLetter : JobQueueStatuses.Queued, DbType.String);
            Add(update, "run_after", retryAt, DbType.DateTimeOffset);
            Add(update, "error_code", safeErrorCode, DbType.String);
            Add(update, "dead_lettered", deadLettered, DbType.Boolean);
            Add(update, "now", now, DbType.DateTimeOffset);
            Add(update, "id", jobId, DbType.Guid);
            await update.ExecuteNonQueryAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new JobFailureResult(!deadLettered, deadLettered, retryAt);
        }
        finally { if (openedHere) await connection.CloseAsync(); }
    }

    public async Task<JobPage> ListAsync(Guid tenantId, string? status, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        if (tenantId == Guid.Empty) throw new ArgumentException("A job tenant id is required.", nameof(tenantId));
        if (status is not null && !JobQueueStatuses.All.Contains(status, StringComparer.Ordinal))
            throw new ArgumentException("The job status filter is not supported.", nameof(status));
        if (page < 1) throw new ArgumentOutOfRangeException(nameof(page));
        if (pageSize is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(pageSize));
        if (page > int.MaxValue / pageSize) throw new ArgumentOutOfRangeException(nameof(page));

        var connection = db.Database.GetDbConnection();
        var openedHere = await OpenAsync(connection, cancellationToken);
        try
        {
            var transaction = db.Database.CurrentTransaction?.GetDbTransaction();
            var filter = status is null ? "" : "\n    AND status = @status";
            int total;
            await using (var count = connection.CreateCommand())
            {
                count.Transaction = transaction;
                count.CommandText = "SELECT COUNT(*) FROM job_queue WHERE tenant_id = @tenant_id" + filter;
                Add(count, "tenant_id", tenantId, DbType.Guid);
                if (status is not null) Add(count, "status", status, DbType.String);
                total = Convert.ToInt32(await count.ExecuteScalarAsync(cancellationToken));
            }

            var items = new List<JobRecord>();
            await using (var select = connection.CreateCommand())
            {
                select.Transaction = transaction;
                select.CommandText = """
                    SELECT id, type, status, execution_id, correlation_id, attempts, max_attempts, replay_count, max_replays,
                        run_after, created_at, completed_at, dead_lettered_at, last_replay_at, locked_until, last_error
                    FROM job_queue
                    WHERE tenant_id = @tenant_id
                    """ + filter + """

                    ORDER BY created_at DESC, id DESC
                    LIMIT @limit OFFSET @offset
                    """;
                Add(select, "tenant_id", tenantId, DbType.Guid);
                if (status is not null) Add(select, "status", status, DbType.String);
                Add(select, "limit", pageSize, DbType.Int32);
                Add(select, "offset", (page - 1) * pageSize, DbType.Int32);
                await using var reader = await select.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken)) items.Add(ReadJobRecord(reader));
            }
            return new JobPage(items, total, page, pageSize);
        }
        finally { if (openedHere) await connection.CloseAsync(); }
    }

    public async Task<JobReplayResult> ReplayAsync(Guid tenantId, Guid jobId, CancellationToken cancellationToken = default)
    {
        if (tenantId == Guid.Empty) throw new ArgumentException("A job tenant id is required.", nameof(tenantId));
        if (jobId == Guid.Empty) throw new ArgumentException("A job id is required.", nameof(jobId));

        var connection = db.Database.GetDbConnection();
        var openedHere = await OpenAsync(connection, cancellationToken);
        DbTransaction? localTransaction = null;
        try
        {
            var activeTransaction = db.Database.CurrentTransaction?.GetDbTransaction();
            if (activeTransaction is null)
            {
                localTransaction = await connection.BeginTransactionAsync(cancellationToken);
                activeTransaction = localTransaction;
            }

            JobRecord? current;
            await using (var select = connection.CreateCommand())
            {
                select.Transaction = activeTransaction;
                select.CommandText = """
                    SELECT id, type, status, execution_id, correlation_id, attempts, max_attempts, replay_count, max_replays,
                        run_after, created_at, completed_at, dead_lettered_at, last_replay_at, locked_until, last_error
                    FROM job_queue
                    WHERE id = @id AND tenant_id = @tenant_id
                    FOR UPDATE
                    """;
                Add(select, "id", jobId, DbType.Guid);
                Add(select, "tenant_id", tenantId, DbType.Guid);
                await using (var reader = await select.ExecuteReaderAsync(cancellationToken))
                {
                    current = await reader.ReadAsync(cancellationToken) ? ReadJobRecord(reader) : null;
                }
            }
            if (current is null)
            {
                if (localTransaction is not null) await localTransaction.CommitAsync(cancellationToken);
                return JobReplayResult.NotFound();
            }

            if (!JobQueueStatuses.Replayable.Contains(current.Status, StringComparer.Ordinal))
            {
                if (localTransaction is not null) await localTransaction.CommitAsync(cancellationToken);
                return new JobReplayResult(JobReplayOutcome.InvalidState, current, current.Status, current.Attempts,
                    current.ReplayCount, current.LastError, current.DeadLetteredAt);
            }

            if (current.ReplayCount >= current.MaxReplays)
            {
                if (localTransaction is not null) await localTransaction.CommitAsync(cancellationToken);
                return new JobReplayResult(JobReplayOutcome.ReplayLimitReached, current, current.Status, current.Attempts,
                    current.ReplayCount, current.LastError, current.DeadLetteredAt);
            }

            var now = timeProvider.GetUtcNow();
            await using (var update = connection.CreateCommand())
            {
                update.Transaction = activeTransaction;
                update.CommandText = """
                    UPDATE job_queue SET status = 'Queued', attempts = 0, run_after = @now, locked_by = NULL,
                        locked_until = NULL, completed_at = NULL, dead_lettered_at = NULL,
                        replay_count = replay_count + 1, last_replay_at = @now
                    WHERE id = @id AND tenant_id = @tenant_id
                    """;
                Add(update, "now", now, DbType.DateTimeOffset);
                Add(update, "id", jobId, DbType.Guid);
                Add(update, "tenant_id", tenantId, DbType.Guid);
                await update.ExecuteNonQueryAsync(cancellationToken);
            }

            if (localTransaction is not null) await localTransaction.CommitAsync(cancellationToken);
            var replayed = current with
            {
                Status = JobQueueStatuses.Queued,
                Attempts = 0,
                ReplayCount = current.ReplayCount + 1,
                RunAfter = now,
                CompletedAt = null,
                DeadLetteredAt = null,
                LastReplayAt = now,
                LockedUntil = null
            };
            return new JobReplayResult(JobReplayOutcome.Replayed, replayed, current.Status, current.Attempts,
                current.ReplayCount, current.LastError, current.DeadLetteredAt);
        }
        finally
        {
            if (localTransaction is not null) await localTransaction.DisposeAsync();
            if (openedHere) await connection.CloseAsync();
        }
    }

    public async Task<bool> AttachExecutionAsync(Guid jobId, Guid tenantId, Guid executionId, CancellationToken cancellationToken = default)
    {
        if (jobId == Guid.Empty) throw new ArgumentException("A job id is required.", nameof(jobId));
        if (tenantId == Guid.Empty) throw new ArgumentException("A job tenant id is required.", nameof(tenantId));
        if (executionId == Guid.Empty) throw new ArgumentException("An execution id is required.", nameof(executionId));

        var connection = db.Database.GetDbConnection();
        var openedHere = await OpenAsync(connection, cancellationToken);
        try
        {
            await using var command = connection.CreateCommand();
            command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
            command.CommandText = """
                UPDATE job_queue SET execution_id = @execution_id
                WHERE id = @id AND tenant_id = @tenant_id
                    AND EXISTS (SELECT 1 FROM executions WHERE id = @execution_id AND tenant_id = @tenant_id)
                """;
            Add(command, "execution_id", executionId, DbType.Guid);
            Add(command, "id", jobId, DbType.Guid);
            Add(command, "tenant_id", tenantId, DbType.Guid);
            return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
        }
        finally { if (openedHere) await connection.CloseAsync(); }
    }

    private static JobRecord ReadJobRecord(DbDataReader reader) => new(
        reader.GetGuid(0),
        reader.GetString(1),
        reader.GetString(2),
        reader.IsDBNull(3) ? null : reader.GetGuid(3),
        reader.GetString(4),
        reader.GetInt32(5),
        reader.GetInt32(6),
        reader.GetInt32(7),
        reader.GetInt32(8),
        reader.GetFieldValue<DateTimeOffset>(9),
        reader.GetFieldValue<DateTimeOffset>(10),
        reader.IsDBNull(11) ? null : reader.GetFieldValue<DateTimeOffset>(11),
        reader.IsDBNull(12) ? null : reader.GetFieldValue<DateTimeOffset>(12),
        reader.IsDBNull(13) ? null : reader.GetFieldValue<DateTimeOffset>(13),
        reader.IsDBNull(14) ? null : reader.GetFieldValue<DateTimeOffset>(14),
        reader.IsDBNull(15) ? null : reader.GetString(15));

    private async Task<int> ExecuteOwnershipUpdateAsync(string sql, Guid jobId, string workerId, DateTimeOffset now,
        DateTimeOffset value, CancellationToken cancellationToken)
    {
        ValidateWorker(workerId);
        var connection = db.Database.GetDbConnection();
        var openedHere = await OpenAsync(connection, cancellationToken);
        try
        {
            await using var command = connection.CreateCommand();
            command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
            command.CommandText = sql;
            Add(command, "id", jobId, DbType.Guid);
            Add(command, "worker_id", workerId, DbType.String);
            Add(command, "now", now, DbType.DateTimeOffset);
            if (sql.Contains("@new_locked_until", StringComparison.Ordinal)) Add(command, "new_locked_until", value, DbType.DateTimeOffset);
            return await command.ExecuteNonQueryAsync(cancellationToken);
        }
        finally { if (openedHere) await connection.CloseAsync(); }
    }

    private static async Task<bool> OpenAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        if (connection.State == ConnectionState.Open) return false;
        await connection.OpenAsync(cancellationToken);
        return true;
    }

    private static void Add(DbCommand command, string name, object? value, DbType dbType)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.DbType = dbType;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }

    private static void ValidateWorkerAndLease(string workerId, TimeSpan leaseDuration)
    {
        ValidateWorker(workerId);
        if (leaseDuration <= TimeSpan.Zero || leaseDuration > TimeSpan.FromHours(1))
            throw new ArgumentOutOfRangeException(nameof(leaseDuration), "A job lease must be greater than zero and no longer than one hour.");
    }

    private static void ValidateWorker(string workerId)
    {
        if (string.IsNullOrWhiteSpace(workerId) || workerId.Length > 120)
            throw new ArgumentException("A worker id of 1-120 characters is required.", nameof(workerId));
    }
}
