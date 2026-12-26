using Dapper;
using MyBlazorPlayground.Data.Audit;
using MyBlazorPlayground.Domain.Bridge;
using Npgsql;

namespace MyBlazorPlayground.Data.Bridge;

public sealed class BridgeStore(Database database) : IBridgeRelay
{
    private const string ChannelSelect =
        """
        SELECT id, app, name, description, epoch, enabled, max_record_bytes, capacity_bytes, last_seq, record_count, used_bytes
        FROM bridge_channel
        """;

    public async Task<IReadOnlyList<BridgeChannel>> ListAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await database.OpenAsync(cancellationToken);
        return (await connection.QueryAsync<BridgeChannel>(new CommandDefinition(
            ChannelSelect + " ORDER BY app, name",
            cancellationToken: cancellationToken))).AsList();
    }

    public async Task<BridgeChannel?> FindAsync(string app, string name, CancellationToken cancellationToken = default)
    {
        await using var connection = await database.OpenAsync(cancellationToken);
        return await connection.QuerySingleOrDefaultAsync<BridgeChannel>(new CommandDefinition(
            ChannelSelect + " WHERE app = @app AND name = @name",
            new { app, name },
            cancellationToken: cancellationToken));
    }

    public async Task<IReadOnlyList<BridgeRecord>> ReadAsync(Guid channelId, long afterSeq, int limit, long maxBytes, CancellationToken cancellationToken = default)
    {
        await using var connection = await database.OpenAsync(cancellationToken);
        return (await connection.QueryAsync<BridgeRecord>(new CommandDefinition(
            """
            WITH page AS (
                SELECT seq, size FROM bridge_record
                WHERE channel_id = @channelId AND seq > @afterSeq
                ORDER BY seq
                LIMIT @limit
            ), running AS (
                SELECT seq, sum(size) OVER (ORDER BY seq) AS bytes, row_number() OVER (ORDER BY seq) AS position FROM page
            )
            SELECT r.seq, r.id, r.data
            FROM running JOIN bridge_record r ON r.channel_id = @channelId AND r.seq = running.seq
            WHERE running.bytes <= @maxBytes OR running.position = 1
            ORDER BY r.seq
            """,
            new { channelId, afterSeq, limit, maxBytes },
            cancellationToken: cancellationToken))).AsList();
    }

    public async Task<byte[]?> OpenAsync(Guid channelId, byte[] id, CancellationToken cancellationToken = default)
    {
        await using var connection = await database.OpenAsync(cancellationToken);
        return await connection.ExecuteScalarAsync<byte[]?>(new CommandDefinition(
            "SELECT data FROM bridge_record WHERE channel_id = @channelId AND id = @id",
            new { channelId, id },
            cancellationToken: cancellationToken));
    }

    public Task<BridgePushResult?> PushAsync(Guid channelId, IReadOnlyList<byte[]> records, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(records);
        return database.InTransactionAsync(async (connection, transaction) =>
        {
            var channel = await LockAsync(connection, transaction, channelId, cancellationToken);
            if (channel is not { Enabled: true })
            {
                return null;
            }

            var ids = records.Select(record => BridgeRules.IdOf(record)).ToArray();
            var known = await IdsAsync("bridge_record", connection, transaction, channelId, ids, cancellationToken);
            var removed = await IdsAsync("bridge_removal", connection, transaction, channelId, ids, cancellationToken);
            var outcomes = new BridgePushOutcome[records.Count];
            var fresh = new List<int>();
            for (var index = 0; index < records.Count; index++)
            {
                var key = BridgeRules.FormatId(ids[index]);
                outcomes[index] = records[index].Length switch
                {
                    0 => BridgePushOutcome.Empty,
                    var length when length > channel.MaxRecordBytes => BridgePushOutcome.TooLarge,
                    _ when removed.Contains(key) => BridgePushOutcome.Removed,
                    _ when !known.Add(key) => BridgePushOutcome.Known,
                    _ => BridgePushOutcome.Stored,
                };
                if (outcomes[index] == BridgePushOutcome.Stored)
                {
                    fresh.Add(index);
                }
            }

            if (fresh.Count > 0)
            {
                await InsertAsync(connection, transaction, channel, fresh.Select(index => ids[index]).ToArray(), fresh.Select(index => records[index]).ToArray(), cancellationToken);
                await EvictAsync(connection, transaction, channelId, cancellationToken);
            }

            return new BridgePushResult(channel.Epoch, outcomes);
        }, cancellationToken);
    }

    public async Task<IReadOnlyList<BridgeRecordSummary>> RecentAsync(Guid channelId, long? before, int limit, CancellationToken cancellationToken = default)
    {
        await using var connection = await database.OpenAsync(cancellationToken);
        return (await connection.QueryAsync<BridgeRecordSummary>(new CommandDefinition(
            """
            SELECT seq, id, size, received_at FROM bridge_record
            WHERE channel_id = @channelId AND (@before::bigint IS NULL OR seq < @before::bigint)
            ORDER BY seq DESC
            LIMIT @limit
            """,
            new { channelId, before, limit },
            cancellationToken: cancellationToken))).AsList();
    }

    public async Task<IReadOnlyList<BridgeRemoval>> RemovalsAsync(Guid channelId, int limit, CancellationToken cancellationToken = default)
    {
        await using var connection = await database.OpenAsync(cancellationToken);
        return (await connection.QueryAsync<BridgeRemoval>(new CommandDefinition(
            """
            SELECT r.id, r.removed_at, p.display_name AS removed_by_name
            FROM bridge_removal r LEFT JOIN person p ON p.id = r.removed_by
            WHERE r.channel_id = @channelId
            ORDER BY r.removed_at DESC
            LIMIT @limit
            """,
            new { channelId, limit },
            cancellationToken: cancellationToken))).AsList();
    }

    public Task<bool> CreateAsync(BridgeChannelEdit edit, AuditEntry audit, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(edit);
        return ChangeAsync(
            """
            INSERT INTO bridge_channel (id, app, name, description, max_record_bytes, capacity_bytes)
            VALUES (@id, @App, @Name, @Description, @MaxRecordBytes, @CapacityBytes)
            ON CONFLICT (app, name) DO NOTHING
            """,
            new { id = Guid.CreateVersion7(), edit.App, edit.Name, edit.Description, edit.MaxRecordBytes, edit.CapacityBytes },
            audit,
            cancellationToken);
    }

    public Task<bool> UpdateAsync(Guid channelId, BridgeChannelEdit edit, AuditEntry audit, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(edit);
        return database.InTransactionAsync(async (connection, transaction) =>
        {
            var changed = await ExecuteAsync(
                connection,
                transaction,
                "UPDATE bridge_channel SET description = @Description, max_record_bytes = @MaxRecordBytes, capacity_bytes = @CapacityBytes WHERE id = @channelId",
                new { channelId, edit.Description, edit.MaxRecordBytes, edit.CapacityBytes },
                cancellationToken);
            if (changed == 0)
            {
                return false;
            }

            await EvictAsync(connection, transaction, channelId, cancellationToken);
            await AuditLog.WriteAsync(connection, transaction, audit, cancellationToken);
            return true;
        }, cancellationToken);
    }

    public Task<bool> SetEnabledAsync(Guid channelId, bool enabled, AuditEntry audit, CancellationToken cancellationToken = default) =>
        ChangeAsync("UPDATE bridge_channel SET enabled = @enabled WHERE id = @channelId AND enabled <> @enabled", new { channelId, enabled }, audit, cancellationToken);

    public Task<bool> DeleteAsync(Guid channelId, AuditEntry audit, CancellationToken cancellationToken = default) =>
        ChangeAsync("DELETE FROM bridge_channel WHERE id = @channelId AND NOT enabled", new { channelId }, audit, cancellationToken);

    public Task<bool> EmptyAsync(Guid channelId, AuditEntry audit, CancellationToken cancellationToken = default) =>
        database.InTransactionAsync(async (connection, transaction) =>
        {
            if (await LockAsync(connection, transaction, channelId, cancellationToken) is null)
            {
                return false;
            }

            await ExecuteAsync(connection, transaction, "DELETE FROM bridge_record WHERE channel_id = @channelId", new { channelId }, cancellationToken);
            await ExecuteAsync(connection, transaction, "UPDATE bridge_channel SET record_count = 0, used_bytes = 0 WHERE id = @channelId", new { channelId }, cancellationToken);
            await AuditLog.WriteAsync(connection, transaction, audit, cancellationToken);
            return true;
        }, cancellationToken);

    public Task<bool> RemoveAsync(Guid channelId, byte[] id, Guid actorId, AuditEntry audit, CancellationToken cancellationToken = default) =>
        database.InTransactionAsync(async (connection, transaction) =>
        {
            if (await LockAsync(connection, transaction, channelId, cancellationToken) is null)
            {
                return false;
            }

            var added = await ExecuteAsync(
                connection,
                transaction,
                "INSERT INTO bridge_removal (channel_id, id, removed_by) VALUES (@channelId, @id, @actorId) ON CONFLICT DO NOTHING",
                new { channelId, id, actorId },
                cancellationToken);
            if (added == 0)
            {
                return false;
            }

            await DeleteRecordsAsync(connection, transaction, "id = @id", new { channelId, id, overhead = BridgeRules.RecordOverheadBytes }, cancellationToken);
            await AuditLog.WriteAsync(connection, transaction, audit, cancellationToken);
            return true;
        }, cancellationToken);

    public Task<bool> AllowAsync(Guid channelId, byte[] id, AuditEntry audit, CancellationToken cancellationToken = default) =>
        ChangeAsync("DELETE FROM bridge_removal WHERE channel_id = @channelId AND id = @id", new { channelId, id }, audit, cancellationToken);

    private static Task<BridgeChannel?> LockAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid channelId, CancellationToken cancellationToken) =>
        connection.QuerySingleOrDefaultAsync<BridgeChannel>(new CommandDefinition(
            ChannelSelect + " WHERE id = @channelId FOR UPDATE",
            new { channelId },
            transaction,
            cancellationToken: cancellationToken));

    private static async Task<HashSet<string>> IdsAsync(string table, NpgsqlConnection connection, NpgsqlTransaction transaction, Guid channelId, byte[][] ids, CancellationToken cancellationToken) =>
        (await connection.QueryAsync<byte[]>(new CommandDefinition(
            $"SELECT id FROM {table} WHERE channel_id = @channelId AND id = ANY(@ids)",
            new { channelId, ids },
            transaction,
            cancellationToken: cancellationToken))).Select(id => BridgeRules.FormatId(id)).ToHashSet(StringComparer.Ordinal);

    private static async Task InsertAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, BridgeChannel channel, byte[][] ids, byte[][] data, CancellationToken cancellationToken)
    {
        await ExecuteAsync(
            connection,
            transaction,
            """
            INSERT INTO bridge_record (channel_id, seq, id, size, data)
            SELECT @channelId, @lastSeq + t.position, t.id, octet_length(t.data), t.data
            FROM unnest(@ids, @data) WITH ORDINALITY AS t (id, data, position)
            """,
            new { channelId = channel.Id, lastSeq = channel.LastSeq, ids, data },
            cancellationToken);
        await ExecuteAsync(
            connection,
            transaction,
            """
            UPDATE bridge_channel
            SET last_seq = last_seq + @count, record_count = record_count + @count, used_bytes = used_bytes + @bytes
            WHERE id = @channelId
            """,
            new { channelId = channel.Id, count = (long)data.Length, bytes = data.Sum(record => BridgeRules.Cost(record.Length)) },
            cancellationToken);
    }

    private static async Task EvictAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid channelId, CancellationToken cancellationToken)
    {
        var excess = await connection.ExecuteScalarAsync<long>(new CommandDefinition(
            "SELECT used_bytes - capacity_bytes FROM bridge_channel WHERE id = @channelId",
            new { channelId },
            transaction,
            cancellationToken: cancellationToken));
        if (excess > 0)
        {
            await DeleteRecordsAsync(
                connection,
                transaction,
                """
                seq <= (
                    SELECT seq FROM (
                        SELECT seq, sum(size + @overhead::bigint) OVER (ORDER BY seq) AS freed
                        FROM bridge_record WHERE channel_id = @channelId
                    ) oldest
                    WHERE freed >= @excess
                    ORDER BY seq
                    LIMIT 1
                )
                """,
                new { channelId, excess, overhead = BridgeRules.RecordOverheadBytes },
                cancellationToken);
        }
    }

    private static Task<int> DeleteRecordsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string filter, object parameters, CancellationToken cancellationToken) =>
        ExecuteAsync(
            connection,
            transaction,
            $"""
            WITH gone AS (
                DELETE FROM bridge_record WHERE channel_id = @channelId AND {filter} RETURNING size
            ), total AS (
                SELECT count(*) AS records, coalesce(sum(size + @overhead::bigint), 0)::bigint AS bytes FROM gone
            )
            UPDATE bridge_channel SET record_count = record_count - total.records, used_bytes = used_bytes - total.bytes
            FROM total WHERE id = @channelId
            """,
            parameters,
            cancellationToken);

    private static Task<int> ExecuteAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, object parameters, CancellationToken cancellationToken) =>
        connection.ExecuteAsync(new CommandDefinition(sql, parameters, transaction, cancellationToken: cancellationToken));

    private Task<bool> ChangeAsync(string sql, object parameters, AuditEntry audit, CancellationToken cancellationToken) =>
        database.InTransactionAsync(async (connection, transaction) =>
        {
            if (await ExecuteAsync(connection, transaction, sql, parameters, cancellationToken) == 0)
            {
                return false;
            }

            await AuditLog.WriteAsync(connection, transaction, audit, cancellationToken);
            return true;
        }, cancellationToken);
}
