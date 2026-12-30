using System.ComponentModel;
using Microsoft.Data.Sqlite;
using TypedXaml.Wpf.Controls;

namespace PagedGridBenchmark;

public sealed record Loan(int Id, string Equipment, string Borrower);

// The fixture is immutable. Id is a dense, one-based key, so the unsorted
// query can seek directly. A mutable database needs a consistent read revision.
internal sealed class LoanStore(string file) : IGridPageSource<Loan, int>
{
    internal const string Special = "Ålesund 100%_";
    internal int Requests, Materialized, Active, Peak;
    private sealed record CountResult(string Search, int Total);
    private CountResult? latestCount;

    internal static void Seed(string path, int count)
    {
        using var connection = Open(path, SqliteOpenMode.ReadWriteCreate);
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE loans (id INTEGER PRIMARY KEY, equipment TEXT NOT NULL, borrower TEXT NOT NULL, folded TEXT NOT NULL);
            WITH RECURSIVE ids(id) AS (SELECT 1 UNION ALL SELECT id+1 FROM ids WHERE id < $count)
            INSERT INTO loans
            SELECT id, printf('Camera %07d',id),
                CASE WHEN id IN (43,$count-5) THEN $special WHEN id=44 THEN 'Ålesund 100xx' ELSE printf('Team %03d', id%251) END,
                printf('CAMERA %07d ',id) ||
                CASE WHEN id IN (43,$count-5) THEN $folded WHEN id=44 THEN 'ÅLESUND 100XX' ELSE printf('TEAM %03d',id%251) END
            FROM ids;
            CREATE INDEX by_equipment ON loans(equipment,id);
            CREATE INDEX by_borrower ON loans(borrower,id);
            """;
        command.Parameters.AddWithValue("$count", count);
        command.Parameters.AddWithValue("$special", Special);
        command.Parameters.AddWithValue("$folded", Fold(Special));
        command.ExecuteNonQuery();
    }

    private static SqliteConnection Open(string file, SqliteOpenMode mode = SqliteOpenMode.ReadOnly)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = file, Mode = mode, Pooling = false }.ToString());
        connection.Open();
        return connection;
    }

    private static string Fold(string text) => text.Trim().ToUpperInvariant();
    private static bool Dense(GridQuery query) =>
        string.IsNullOrWhiteSpace(query.Search) && (query.SortMember is null or "" or nameof(Loan.Id)) &&
        query.SortDirection != ListSortDirection.Descending;

    // Never concatenate a user-supplied column or direction into SQL.
    private static string Order(GridQuery query)
    {
        var name = query.SortMember switch
        {
            null or "" or nameof(Loan.Id) => "id",
            nameof(Loan.Equipment) => "equipment",
            nameof(Loan.Borrower) => "borrower",
            _ => throw new ArgumentException("Unknown sort member.", nameof(query))
        };
        var direction = query.SortDirection == ListSortDirection.Descending ? "DESC" : "ASC";
        return name == "id" ? $"id {direction}" : $"{name} {direction}, id {direction}";
    }

    private static string Filter(SqliteCommand command, GridQuery query)
    {
        if (string.IsNullOrWhiteSpace(query.Search)) return "";
        command.Parameters.AddWithValue("$query", Fold(query.Search));
        return "WHERE instr(folded,$query)>0";
    }

    public ValueTask<GridPage<Loan>> ReadAsync(GridQuery query, int offset, int count, CancellationToken token) =>
        new(Task.Run(() =>
        {
            Interlocked.Increment(ref Requests);
            var active = Interlocked.Increment(ref Active);
            try
            {
                int peak;
                while (active > (peak = Volatile.Read(ref Peak)) &&
                    Interlocked.CompareExchange(ref Peak, active, peak) != peak) { }
                using var db = Open(file);
                using var command = db.CreateCommand();
                var where = Filter(command, query);
                // The fixture never changes. Retain only the latest query's
                // count so a scroll does not repeat a full scan of the filter.
                var cached = Volatile.Read(ref latestCount);
                if (cached is null || cached.Search != query.Search)
                {
                    command.CommandText = $"SELECT COUNT(*) FROM loans {where}";
                    cached = new CountResult(query.Search, Convert.ToInt32(command.ExecuteScalar()));
                    Volatile.Write(ref latestCount, cached);
                }
                var total = cached.Total;
                token.ThrowIfCancellationRequested();
                command.CommandText = Dense(query)
                    ? "SELECT id,equipment,borrower FROM loans WHERE id>$offset ORDER BY id LIMIT $take"
                    : $"SELECT id,equipment,borrower FROM loans {where} ORDER BY {Order(query)} LIMIT $take OFFSET $offset";
                command.Parameters.AddWithValue("$offset", offset);
                command.Parameters.AddWithValue("$take", count);
                var rows = new List<Loan>(Math.Min(count, total));
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    token.ThrowIfCancellationRequested();
                    rows.Add(new Loan(reader.GetInt32(0), reader.GetString(1), reader.GetString(2)));
                }
                Interlocked.Add(ref Materialized, rows.Count);
                return new GridPage<Loan>(total, rows);
            }
            finally { Interlocked.Decrement(ref Active); }
        }, token));

    public ValueTask<int?> LocateAsync(GridQuery query, int key, CancellationToken token) =>
        Position(query, key, null, 0, false, token);

    public ValueTask<int?> FindAsync(GridQuery query, string text, int startIndex, bool backwards, CancellationToken token) =>
        Position(query, null, text, startIndex, backwards, token);

    private ValueTask<int?> Position(GridQuery query, int? key, string? text, int start, bool backwards, CancellationToken token) =>
        new(Task.Run<int?>(() =>
        {
            using var db = Open(file);
            using var command = db.CreateCommand();
            var where = Filter(command, query);
            // For a filtered/sorted view, SQLite computes the rank. Only a
            // matching index crosses the boundary into the application.
            var rank = Dense(query) ? "id-1" : $"row_number() OVER (ORDER BY {Order(query)})-1";
            var sql = $"WITH ranked AS (SELECT id,folded,{rank} AS pos FROM loans {where}) SELECT pos FROM ranked ";
            if (key is not null)
            {
                command.CommandText = sql + "WHERE id=$key";
                command.Parameters.AddWithValue("$key", key.Value);
            }
            else
            {
                command.CommandText = sql + "WHERE instr(folded,$text)>0 ORDER BY " +
                    (backwards ? "pos>$start, pos DESC" : "pos<$start, pos ASC") + " LIMIT 1";
                command.Parameters.AddWithValue("$text", Fold(text!));
                command.Parameters.AddWithValue("$start", start);
            }
            var result = command.ExecuteScalar();
            token.ThrowIfCancellationRequested();
            return result is null ? null : Convert.ToInt32(result);
        }, token));
}
