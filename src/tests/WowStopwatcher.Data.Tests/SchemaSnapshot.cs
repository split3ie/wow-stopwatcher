using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace WowStopwatcher.Data.Tests;

/// <summary>
/// The structure of a database as comparable text: for every table its columns, foreign keys and CHECK constraints, for every index its definition.
/// The table SQL text itself is not compared, because <c>ALTER TABLE</c> changes its layout without changing the structure.
/// </summary>
internal static class SchemaSnapshot
{
    public static string Take(SqliteConnection connection)
    {
        var entries = new List<string>();
        foreach (var (type, name, table, sql) in Read(connection))
        {
            if (name == "sqlite_sequence")
            {
                continue;
            }

            if (type == "table")
            {
                entries.Add($"table {name}\n  columns: {Rows(connection, $"PRAGMA table_info('{name}')", 1, 2, 3, 4, 5)}\n"
                    + $"  foreign keys: {Rows(connection, $"PRAGMA foreign_key_list('{name}')", 2, 3, 4, 5, 6)}\n"
                    + $"  checks: {string.Join(" ; ", Checks(sql ?? string.Empty).Order())}");
            }
            else
            {
                entries.Add($"{type} {name} on {table}: {Normalize(sql ?? "(automatic)")}");
            }
        }

        return string.Join("\n", entries.Order(StringComparer.Ordinal));
    }

    private static List<(string Type, string Name, string Table, string? Sql)> Read(SqliteConnection connection)
    {
        var result = new List<(string, string, string, string?)>();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT type, name, tbl_name, sql FROM sqlite_master";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            result.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3)));
        }

        return result;
    }

    private static string Rows(SqliteConnection connection, string pragma, params int[] columns)
    {
        using var command = connection.CreateCommand();
        command.CommandText = pragma;
        using var reader = command.ExecuteReader();
        var rows = new List<string>();
        while (reader.Read())
        {
            rows.Add(string.Join("|", columns.Select(c => reader.IsDBNull(c) ? "null" : Convert.ToString(reader.GetValue(c)))));
        }

        // Column order matters for columns; foreign keys are compared as a set.
        return pragma.StartsWith("PRAGMA table_info", StringComparison.Ordinal)
            ? string.Join(" ; ", rows)
            : string.Join(" ; ", rows.Order(StringComparer.Ordinal));
    }

    /// <summary>Every <c>CHECK (...)</c> expression of a CREATE TABLE statement, whitespace-normalized.</summary>
    private static IEnumerable<string> Checks(string sql)
    {
        foreach (Match match in Regex.Matches(sql, @"CHECK\s*\(", RegexOptions.IgnoreCase))
        {
            var depth = 1;
            var i = match.Index + match.Length;
            var start = i;
            while (i < sql.Length && depth > 0)
            {
                depth += sql[i] == '(' ? 1 : sql[i] == ')' ? -1 : 0;
                i++;
            }

            yield return Normalize(sql[start..(i - 1)]);
        }
    }

    private static string Normalize(string sql) =>
        new StringBuilder(Regex.Replace(sql, @"\s+", " ").Replace("\"", string.Empty).Trim()).ToString();
}
