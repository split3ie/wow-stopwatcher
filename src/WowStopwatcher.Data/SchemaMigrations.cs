using Microsoft.Data.Sqlite;

namespace WowStopwatcher.Data;

/// <summary>
/// The schema steps, one per version: <see cref="Up"/> goes from version N-1 to N, <see cref="Down"/> from N to N-1.
/// Each step runs in its own transaction and sets <c>PRAGMA user_version</c>. A step that rebuilds a table switches foreign keys off outside the
/// transaction (the documented way, so a dropped table does not cascade into its children) and back on afterwards.
/// Downgrades are lossy by design: they drop what the upgrade added (columns, tables, indexes), and the two rebuilds map data back
/// (<c>paid</c> becomes <c>sent</c>; <c>automatic</c> placeholders are deleted). The oldest version a database can be downgraded to is 1.
/// </summary>
internal static class SchemaMigrations
{
    /// <summary>Applies the step that brings the schema from <paramref name="version"/> - 1 to <paramref name="version"/> (1..<see cref="SqliteDatabase.LatestSchemaVersion"/>).</summary>
    public static void Up(SqliteConnection connection, int version)
    {
        switch (version)
        {
            case 1: Apply(connection, 1, UpTo1); break;
            case 2: Apply(connection, 2, UpTo2); break;
            case 3: Apply(connection, 3, UpTo3); break;
            case 4: Apply(connection, 4, UpTo4); break;
            case 5: Apply(connection, 5, UpTo5); break;
            case 6: Apply(connection, 6, UpTo6); break;
            case 7: Apply(connection, 7, UpTo7); break;
            case 8: Apply(connection, 8, UpTo8); break;
            case 9: Apply(connection, 9, UpTo9); break;
            case 10: Apply(connection, 10, UpTo10); break;
            case 11: Apply(connection, 11, UpTo11); break;
            case 12: Apply(connection, 12, UpTo12); break;
            case 13: Apply(connection, 13, UpTo13); break;
            case 14: Apply(connection, 14, UpTo14); break;
            case 15: Apply(connection, 15, UpTo15); break;
            case 16: Apply(connection, 16, UpTo16); break;
            case 17: Apply(connection, 17, UpTo17); break;
            case 18: Apply(connection, 18, UpTo18); break;
            case 19: ApplyRebuild(connection, 19, UpTo19); break;
            case 20: Apply(connection, 20, UpTo20); break;
            default: throw new ArgumentOutOfRangeException(nameof(version), version, "There is no upgrade step for this version.");
        }
    }

    /// <summary>Applies the step that brings the schema from <paramref name="version"/> to <paramref name="version"/> - 1 (2..<see cref="SqliteDatabase.LatestSchemaVersion"/>).</summary>
    public static void Down(SqliteConnection connection, int version)
    {
        switch (version)
        {
            case 2: Apply(connection, 1, DownFrom2); break;
            case 3: Apply(connection, 2, DownFrom3); break;
            case 4: Apply(connection, 3, DownFrom4); break;
            case 5: Apply(connection, 4, DownFrom5); break;
            case 6: Apply(connection, 5, DownFrom6); break;
            case 7: Apply(connection, 6, DownFrom7); break;
            case 8: ApplyRebuild(connection, 7, DownFrom8); break;
            case 9: ApplyRebuild(connection, 8, DownFrom9); break;
            case 10: Apply(connection, 9, DownFrom10); break;
            case 11: Apply(connection, 10, DownFrom11); break;
            case 12: Apply(connection, 11, DownFrom12); break;
            case 13: Apply(connection, 12, DownFrom13); break;
            case 14: Apply(connection, 13, DownFrom14); break;
            case 15: Apply(connection, 14, DownFrom15); break;
            case 16: Apply(connection, 15, DownFrom16); break;
            case 17: Apply(connection, 16, DownFrom17); break;
            case 18: Apply(connection, 17, DownFrom18); break;
            case 19: ApplyRebuild(connection, 18, DownFrom19); break;
            case 20: Apply(connection, 19, DownFrom20); break;
            default: throw new ArgumentOutOfRangeException(nameof(version), version, "There is no downgrade step for this version.");
        }
    }

    // ---- Upgrades ----

    private static void UpTo1(SqliteConnection c, SqliteTransaction t) => Execute(c, """
        CREATE TABLE IF NOT EXISTS stopwatches (
            id TEXT PRIMARY KEY NOT NULL,
            name TEXT NOT NULL,
            color TEXT NOT NULL,
            goal_seconds INTEGER NULL,
            shortcut TEXT NULL,
            sort_order INTEGER NOT NULL,
            is_deleted INTEGER NOT NULL DEFAULT 0
        );
        CREATE TABLE IF NOT EXISTS sessions (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            stopwatch_id TEXT NOT NULL REFERENCES stopwatches(id),
            start_utc INTEGER NOT NULL,
            stop_utc INTEGER NULL
        );
        CREATE INDEX IF NOT EXISTS ix_sessions_start_utc ON sessions(start_utc);
        """, t);

    private static void UpTo2(SqliteConnection c, SqliteTransaction t) =>
        Execute(c, "ALTER TABLE stopwatches ADD COLUMN is_independent INTEGER NOT NULL DEFAULT 0;", t);

    private static void UpTo3(SqliteConnection c, SqliteTransaction t) =>
        Execute(c, "CREATE TABLE IF NOT EXISTS settings (key TEXT PRIMARY KEY NOT NULL, value TEXT NOT NULL);", t);

    private static void UpTo4(SqliteConnection c, SqliteTransaction t)
    {
        // Existing stopwatches become temporary; the migration time counts as their last use (grace period).
        Execute(c, "ALTER TABLE stopwatches ADD COLUMN is_permanent INTEGER NOT NULL DEFAULT 0;", t);
        Execute(c, "ALTER TABLE stopwatches ADD COLUMN active_since_utc INTEGER NULL;", t);
        Execute(c, "UPDATE stopwatches SET active_since_utc = CAST(strftime('%s', 'now') AS INTEGER) * 1000;", t);
    }

    private static void UpTo5(SqliteConnection c, SqliteTransaction t)
    {
        Execute(c, """
            CREATE TABLE goal_changes (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                stopwatch_id TEXT NOT NULL REFERENCES stopwatches(id),
                changed_utc INTEGER NOT NULL,
                previous_goal_seconds INTEGER NULL);
            """, t);
        Execute(c, "CREATE INDEX idx_goal_changes_stopwatch ON goal_changes (stopwatch_id);", t);
    }

    private static void UpTo6(SqliteConnection c, SqliteTransaction t)
    {
        Execute(c, "ALTER TABLE stopwatches ADD COLUMN goal_since_utc INTEGER NULL;", t);
        Execute(c, "ALTER TABLE stopwatches ADD COLUMN goal_per_cycle INTEGER NOT NULL DEFAULT 0;", t);
    }

    private static void UpTo7(SqliteConnection c, SqliteTransaction t)
    {
        // name_language is the language of stopwatches.name (NULL = unknown, legacy rows).
        Execute(c, "ALTER TABLE stopwatches ADD COLUMN name_language TEXT NULL;", t);
        Execute(c, """
            CREATE TABLE stopwatch_names (
                stopwatch_id TEXT NOT NULL REFERENCES stopwatches(id),
                language TEXT NOT NULL,
                name TEXT NOT NULL,
                PRIMARY KEY (stopwatch_id, language));
            """, t);
    }

    private static void UpTo8(SqliteConnection c, SqliteTransaction t) =>
        // Invoicing: companies, their stopwatches and placeholders, invoices with stored days and lines.
        Execute(c, """
            CREATE TABLE companies (
                id TEXT PRIMARY KEY NOT NULL, name TEXT NOT NULL, color TEXT NOT NULL, sort_order INTEGER NOT NULL,
                rate TEXT NOT NULL DEFAULT '0', currency TEXT NOT NULL DEFAULT 'USD', template_file TEXT NULL, template_name TEXT NULL,
                template_sha256 TEXT NULL, file_name_pattern TEXT NOT NULL, ask_destination INTEGER NOT NULL DEFAULT 1, output_folder TEXT NULL,
                next_invoice_number INTEGER NOT NULL DEFAULT 1, created_utc INTEGER NOT NULL, deleted_utc INTEGER NULL);
            CREATE TABLE company_stopwatches (
                company_id TEXT NOT NULL REFERENCES companies(id) ON DELETE CASCADE,
                stopwatch_id TEXT NOT NULL UNIQUE, PRIMARY KEY (company_id, stopwatch_id));
            CREATE TABLE invoice_placeholders (
                id INTEGER PRIMARY KEY, company_id TEXT NOT NULL REFERENCES companies(id) ON DELETE CASCADE,
                alias TEXT NOT NULL, kind TEXT NOT NULL CHECK (kind IN ('static','script')), value TEXT NOT NULL DEFAULT '',
                hidden INTEGER NOT NULL DEFAULT 0, sort_order INTEGER NOT NULL, UNIQUE (company_id, alias));
            CREATE TABLE invoices (
                id INTEGER PRIMARY KEY, company_id TEXT NOT NULL REFERENCES companies(id), year INTEGER NOT NULL,
                month INTEGER NOT NULL, status TEXT NOT NULL CHECK (status IN ('pending','sent')), number INTEGER NULL, file_path TEXT NULL,
                generated_utc INTEGER NULL, generated_input_hash TEXT NULL, sent_utc INTEGER NULL, snapshot_json TEXT NULL,
                UNIQUE (company_id, year, month));
            CREATE TABLE invoice_days (
                invoice_id INTEGER NOT NULL REFERENCES invoices(id) ON DELETE CASCADE, local_date TEXT NOT NULL,
                edited INTEGER NOT NULL, PRIMARY KEY (invoice_id, local_date));
            CREATE TABLE invoice_lines (
                id INTEGER PRIMARY KEY, invoice_id INTEGER NOT NULL REFERENCES invoices(id) ON DELETE CASCADE,
                local_date TEXT NOT NULL, minutes INTEGER NOT NULL CHECK (minutes > 0), note TEXT NOT NULL DEFAULT '', sort_order INTEGER NOT NULL);
            CREATE TABLE invoice_line_sources (
                line_id INTEGER NOT NULL REFERENCES invoice_lines(id) ON DELETE CASCADE,
                stopwatch_id TEXT NOT NULL, stopwatch_name TEXT NOT NULL, sort_order INTEGER NOT NULL, PRIMARY KEY (line_id, stopwatch_id));
            """, t);

    private static void UpTo9(SqliteConnection c, SqliteTransaction t) =>
        // Placeholder kind 'automatic' (the built-in value). SQLite cannot change a CHECK constraint, so the table is rebuilt.
        Execute(c, """
            CREATE TABLE invoice_placeholders_new (
                id INTEGER PRIMARY KEY, company_id TEXT NOT NULL REFERENCES companies(id) ON DELETE CASCADE,
                alias TEXT NOT NULL, kind TEXT NOT NULL CHECK (kind IN ('static','script','automatic')), value TEXT NOT NULL DEFAULT '',
                hidden INTEGER NOT NULL DEFAULT 0, sort_order INTEGER NOT NULL, UNIQUE (company_id, alias));
            INSERT INTO invoice_placeholders_new (id, company_id, alias, kind, value, hidden, sort_order)
                SELECT id, company_id, alias, kind, value, hidden, sort_order FROM invoice_placeholders;
            DROP TABLE invoice_placeholders;
            ALTER TABLE invoice_placeholders_new RENAME TO invoice_placeholders;
            """, t);

    private static void UpTo10(SqliteConnection c, SqliteTransaction t) =>
        // Invoice day start: a default per company and a start for single dates (a start also ends the previous day).
        // invoice_day_starts is not read or written yet: only the company default is used.
        Execute(c, """
            ALTER TABLE companies ADD COLUMN day_start_minutes INTEGER NOT NULL DEFAULT 0;
            CREATE TABLE invoice_day_starts (
                company_id TEXT NOT NULL REFERENCES companies(id) ON DELETE CASCADE, date TEXT NOT NULL,
                start_minutes INTEGER NOT NULL CHECK (start_minutes BETWEEN 0 AND 1439), PRIMARY KEY (company_id, date));
            """, t);

    private static void UpTo11(SqliteConnection c, SqliteTransaction t) =>
        // Reported time for a month: replaces the sum of the billed lines when set.
        Execute(c, "ALTER TABLE invoices ADD COLUMN reported_minutes INTEGER NULL CHECK (reported_minutes > 0);", t);

    private static void UpTo12(SqliteConnection c, SqliteTransaction t) =>
        // Time a line holds from other days (merged across days), so moving time does not show as drift.
        Execute(c, """
            CREATE TABLE invoice_line_moves (
                line_id INTEGER NOT NULL REFERENCES invoice_lines(id) ON DELETE CASCADE,
                from_date TEXT NOT NULL, minutes INTEGER NOT NULL CHECK (minutes > 0), sort_order INTEGER NOT NULL,
                PRIMARY KEY (line_id, sort_order));
            """, t);

    private static void UpTo13(SqliteConnection c, SqliteTransaction t) =>
        // Date format for the date values of a company's invoices (null: the app language's short date).
        Execute(c, "ALTER TABLE companies ADD COLUMN date_format TEXT NULL;", t);

    private static void UpTo14(SqliteConnection c, SqliteTransaction t)
    {
        // Manual resets of per-cycle goals: each cancels the open cycle and starts a new one.
        Execute(c, """
            CREATE TABLE goal_resets (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                stopwatch_id TEXT NOT NULL REFERENCES stopwatches(id),
                reset_utc INTEGER NOT NULL);
            """, t);
        Execute(c, "CREATE INDEX idx_goal_resets_stopwatch ON goal_resets (stopwatch_id);", t);
    }

    private static void UpTo15(SqliteConnection c, SqliteTransaction t) =>
        // A line saved to an external time tracker is billed even without a note.
        Execute(c, "ALTER TABLE invoice_lines ADD COLUMN logged INTEGER NOT NULL DEFAULT 0;", t);

    private static void UpTo16(SqliteConnection c, SqliteTransaction t)
    {
        // Services per company (soft-deleted, so old lines keep their name), a default service name and a service per invoice line.
        Execute(c, "ALTER TABLE companies ADD COLUMN default_service_name TEXT NULL;", t);
        Execute(c, "ALTER TABLE invoice_lines ADD COLUMN service_id TEXT NULL;", t);
        Execute(c, """
            CREATE TABLE company_services (
                id TEXT PRIMARY KEY NOT NULL, company_id TEXT NOT NULL REFERENCES companies(id) ON DELETE CASCADE,
                name TEXT NOT NULL, sort_order INTEGER NOT NULL, is_deleted INTEGER NOT NULL DEFAULT 0);
            """, t);
        Execute(c, "CREATE INDEX idx_company_services_company ON company_services (company_id);", t);
    }

    private static void UpTo17(SqliteConnection c, SqliteTransaction t) =>
        // The month's copy of the company's services and default service name, saved when the invoice is generated or sent.
        Execute(c, "ALTER TABLE invoices ADD COLUMN services_json TEXT NULL;", t);

    private static void UpTo18(SqliteConnection c, SqliteTransaction t)
    {
        // A service name (and the default one) is static text or a script, like a placeholder; stored the same way ("static" or "script").
        Execute(c, "ALTER TABLE company_services ADD COLUMN kind TEXT NOT NULL DEFAULT 'static';", t);
        Execute(c, "ALTER TABLE companies ADD COLUMN default_service_kind TEXT NOT NULL DEFAULT 'static';", t);
    }

    private static void UpTo19(SqliteConnection c, SqliteTransaction t) =>
        // Invoice status 'paid' and its time. SQLite cannot change a CHECK constraint, so invoices is rebuilt (the documented way:
        // foreign keys off outside the transaction, so the dropped table does not cascade into days and lines).
        Execute(c, """
            CREATE TABLE invoices_new (
                id INTEGER PRIMARY KEY, company_id TEXT NOT NULL REFERENCES companies(id), year INTEGER NOT NULL,
                month INTEGER NOT NULL, status TEXT NOT NULL CHECK (status IN ('pending','sent','paid')), number INTEGER NULL, file_path TEXT NULL,
                generated_utc INTEGER NULL, generated_input_hash TEXT NULL, sent_utc INTEGER NULL, snapshot_json TEXT NULL,
                reported_minutes INTEGER NULL CHECK (reported_minutes > 0), services_json TEXT NULL, paid_utc INTEGER NULL,
                UNIQUE (company_id, year, month));
            INSERT INTO invoices_new (id, company_id, year, month, status, number, file_path, generated_utc, generated_input_hash, sent_utc, snapshot_json, reported_minutes, services_json)
                SELECT id, company_id, year, month, status, number, file_path, generated_utc, generated_input_hash, sent_utc, snapshot_json, reported_minutes, services_json FROM invoices;
            DROP TABLE invoices;
            ALTER TABLE invoices_new RENAME TO invoices;
            """, t);

    private static void UpTo20(SqliteConnection c, SqliteTransaction t) =>
        // The folder a generated PDF is moved to when the invoice is marked as sent.
        Execute(c, "ALTER TABLE companies ADD COLUMN sent_folder TEXT NULL;", t);

    // ---- Downgrades ----

    private static void DownFrom2(SqliteConnection c, SqliteTransaction t) =>
        Execute(c, "ALTER TABLE stopwatches DROP COLUMN is_independent;", t);

    private static void DownFrom3(SqliteConnection c, SqliteTransaction t) =>
        Execute(c, "DROP TABLE settings;", t);

    private static void DownFrom4(SqliteConnection c, SqliteTransaction t)
    {
        Execute(c, "ALTER TABLE stopwatches DROP COLUMN is_permanent;", t);
        Execute(c, "ALTER TABLE stopwatches DROP COLUMN active_since_utc;", t);
    }

    private static void DownFrom5(SqliteConnection c, SqliteTransaction t)
    {
        Execute(c, "DROP INDEX idx_goal_changes_stopwatch;", t);
        Execute(c, "DROP TABLE goal_changes;", t);
    }

    private static void DownFrom6(SqliteConnection c, SqliteTransaction t)
    {
        Execute(c, "ALTER TABLE stopwatches DROP COLUMN goal_since_utc;", t);
        Execute(c, "ALTER TABLE stopwatches DROP COLUMN goal_per_cycle;", t);
    }

    private static void DownFrom7(SqliteConnection c, SqliteTransaction t)
    {
        Execute(c, "DROP TABLE stopwatch_names;", t);
        Execute(c, "ALTER TABLE stopwatches DROP COLUMN name_language;", t);
    }

    private static void DownFrom8(SqliteConnection c, SqliteTransaction t) =>
        // Children first. Foreign keys are off, so nothing cascades.
        Execute(c, """
            DROP TABLE invoice_line_sources;
            DROP TABLE invoice_lines;
            DROP TABLE invoice_days;
            DROP TABLE invoices;
            DROP TABLE invoice_placeholders;
            DROP TABLE company_stopwatches;
            DROP TABLE companies;
            """, t);

    private static void DownFrom9(SqliteConnection c, SqliteTransaction t) =>
        // Back to the CHECK without 'automatic': those rows are deleted.
        Execute(c, """
            DELETE FROM invoice_placeholders WHERE kind = 'automatic';
            CREATE TABLE invoice_placeholders_new (
                id INTEGER PRIMARY KEY, company_id TEXT NOT NULL REFERENCES companies(id) ON DELETE CASCADE,
                alias TEXT NOT NULL, kind TEXT NOT NULL CHECK (kind IN ('static','script')), value TEXT NOT NULL DEFAULT '',
                hidden INTEGER NOT NULL DEFAULT 0, sort_order INTEGER NOT NULL, UNIQUE (company_id, alias));
            INSERT INTO invoice_placeholders_new (id, company_id, alias, kind, value, hidden, sort_order)
                SELECT id, company_id, alias, kind, value, hidden, sort_order FROM invoice_placeholders;
            DROP TABLE invoice_placeholders;
            ALTER TABLE invoice_placeholders_new RENAME TO invoice_placeholders;
            """, t);

    private static void DownFrom10(SqliteConnection c, SqliteTransaction t)
    {
        Execute(c, "DROP TABLE invoice_day_starts;", t);
        Execute(c, "ALTER TABLE companies DROP COLUMN day_start_minutes;", t);
    }

    private static void DownFrom11(SqliteConnection c, SqliteTransaction t) =>
        Execute(c, "ALTER TABLE invoices DROP COLUMN reported_minutes;", t);

    private static void DownFrom12(SqliteConnection c, SqliteTransaction t) =>
        Execute(c, "DROP TABLE invoice_line_moves;", t);

    private static void DownFrom13(SqliteConnection c, SqliteTransaction t) =>
        Execute(c, "ALTER TABLE companies DROP COLUMN date_format;", t);

    private static void DownFrom14(SqliteConnection c, SqliteTransaction t)
    {
        Execute(c, "DROP INDEX idx_goal_resets_stopwatch;", t);
        Execute(c, "DROP TABLE goal_resets;", t);
    }

    private static void DownFrom15(SqliteConnection c, SqliteTransaction t) =>
        Execute(c, "ALTER TABLE invoice_lines DROP COLUMN logged;", t);

    private static void DownFrom16(SqliteConnection c, SqliteTransaction t)
    {
        Execute(c, "DROP INDEX idx_company_services_company;", t);
        Execute(c, "DROP TABLE company_services;", t);
        Execute(c, "ALTER TABLE invoice_lines DROP COLUMN service_id;", t);
        Execute(c, "ALTER TABLE companies DROP COLUMN default_service_name;", t);
    }

    private static void DownFrom17(SqliteConnection c, SqliteTransaction t) =>
        Execute(c, "ALTER TABLE invoices DROP COLUMN services_json;", t);

    private static void DownFrom18(SqliteConnection c, SqliteTransaction t)
    {
        Execute(c, "ALTER TABLE company_services DROP COLUMN kind;", t);
        Execute(c, "ALTER TABLE companies DROP COLUMN default_service_kind;", t);
    }

    private static void DownFrom19(SqliteConnection c, SqliteTransaction t) =>
        // 'paid' becomes 'sent' (paid_utc is lost), then invoices is rebuilt with the old CHECK and without paid_utc.
        Execute(c, """
            UPDATE invoices SET status = 'sent' WHERE status = 'paid';
            CREATE TABLE invoices_new (
                id INTEGER PRIMARY KEY, company_id TEXT NOT NULL REFERENCES companies(id), year INTEGER NOT NULL,
                month INTEGER NOT NULL, status TEXT NOT NULL CHECK (status IN ('pending','sent')), number INTEGER NULL, file_path TEXT NULL,
                generated_utc INTEGER NULL, generated_input_hash TEXT NULL, sent_utc INTEGER NULL, snapshot_json TEXT NULL,
                reported_minutes INTEGER NULL CHECK (reported_minutes > 0), services_json TEXT NULL,
                UNIQUE (company_id, year, month));
            INSERT INTO invoices_new (id, company_id, year, month, status, number, file_path, generated_utc, generated_input_hash, sent_utc, snapshot_json, reported_minutes, services_json)
                SELECT id, company_id, year, month, status, number, file_path, generated_utc, generated_input_hash, sent_utc, snapshot_json, reported_minutes, services_json FROM invoices;
            DROP TABLE invoices;
            ALTER TABLE invoices_new RENAME TO invoices;
            """, t);

    private static void DownFrom20(SqliteConnection c, SqliteTransaction t) =>
        Execute(c, "ALTER TABLE companies DROP COLUMN sent_folder;", t);

    // ---- Helpers ----

    /// <summary>Runs <paramref name="body"/> and sets <c>user_version</c> to <paramref name="resultVersion"/> in one transaction.</summary>
    private static void Apply(SqliteConnection connection, int resultVersion, Action<SqliteConnection, SqliteTransaction> body)
    {
        using var transaction = connection.BeginTransaction();
        body(connection, transaction);
        Execute(connection, $"PRAGMA user_version = {resultVersion};", transaction);
        transaction.Commit();
    }

    /// <summary>Like <see cref="Apply"/>, for a step that drops tables: foreign keys are off outside the transaction and on again afterwards.</summary>
    private static void ApplyRebuild(SqliteConnection connection, int resultVersion, Action<SqliteConnection, SqliteTransaction> body)
    {
        Execute(connection, "PRAGMA foreign_keys = OFF;");
        try
        {
            Apply(connection, resultVersion, body);
        }
        finally
        {
            Execute(connection, "PRAGMA foreign_keys = ON;");
        }
    }

    private static void Execute(SqliteConnection connection, string sql, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
