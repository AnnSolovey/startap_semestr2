using System.Data;
using Microsoft.EntityFrameworkCore;
using Sostavok.Api.Data;

namespace Sostavok.Api.Services;

public sealed class RequestThrottle
{
    public async Task<int?> RetryAfterSeconds(AppDbContext db, string key, int limit, TimeSpan window,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var cutoff = now - window;
        var connection = db.Database.GetDbConnection();
        var openedHere = connection.State != ConnectionState.Open;
        if (openedHere)
        {
            await db.Database.OpenConnectionAsync(cancellationToken);
        }

        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO "RequestRateLimits" AS current_window ("Key", "WindowStartedAt", "Count")
                VALUES (@key, @now, 1)
                ON CONFLICT ("Key") DO UPDATE SET
                    "WindowStartedAt" = CASE
                        WHEN current_window."WindowStartedAt" <= @cutoff THEN EXCLUDED."WindowStartedAt"
                        ELSE current_window."WindowStartedAt"
                    END,
                    "Count" = CASE
                        WHEN current_window."WindowStartedAt" <= @cutoff THEN 1
                        ELSE current_window."Count" + 1
                    END
                RETURNING CASE
                    WHEN "Count" > @limit THEN GREATEST(1,
                        CEIL(EXTRACT(EPOCH FROM ("WindowStartedAt" + @window - @now)))::integer)
                    ELSE NULL
                END;
                """;
            AddParameter(command, "key", key);
            AddParameter(command, "now", now);
            AddParameter(command, "cutoff", cutoff);
            AddParameter(command, "limit", limit);
            AddParameter(command, "window", window);

            var value = await command.ExecuteScalarAsync(cancellationToken);
            return value is null or DBNull ? null : Convert.ToInt32(value);
        }
        finally
        {
            if (openedHere)
            {
                await db.Database.CloseConnectionAsync();
            }
        }
    }

    private static void AddParameter(System.Data.Common.DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }
}
