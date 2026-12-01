using Microsoft.Data.Sqlite;
using WowStopwatcher.Core.Invoicing;

namespace WowStopwatcher.Data.Tests;

public class InvoicingRepositoryTests
{
    private static Company NewCompany(string id, int order = 0, decimal rate = 12.5m) => new(
        id, id.ToUpperInvariant(), "#2F6FEB", order, rate, "EUR", "t/a.docx", "a.docx", "abc", "{{number}}-{{company}}", true, null, 1);

    private static StoredInvoiceDay Day(int d, bool edited, params InvoiceLine[] lines) =>
        new(new DateOnly(2026, 11, d), edited, lines);

    private static InvoiceLine Line(int d, int minutes, string note, params (string Id, string Name)[] sources) =>
        new(new DateOnly(2026, 11, d), minutes, note, sources.Select(s => new InvoiceLineSource(s.Id, s.Name)).ToList());

    private static (TempDatabase Db, SqliteCompanyRepository Companies, SqliteInvoiceRepository Invoices) Setup()
    {
        var db = new TempDatabase();
        return (db, new SqliteCompanyRepository(db.Database), new SqliteInvoiceRepository(db.Database));
    }

    [Fact]
    public void Migration_V7ToV8_KeepsDataAndCreatesTables()
    {
        var folder = Path.Combine(Path.GetTempPath(), "wowstopwatcher-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "v7.db");
        try
        {
            using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    CREATE TABLE stopwatches (
                        id TEXT PRIMARY KEY NOT NULL, name TEXT NOT NULL, color TEXT NOT NULL,
                        goal_seconds INTEGER NULL, shortcut TEXT NULL, sort_order INTEGER NOT NULL,
                        is_deleted INTEGER NOT NULL DEFAULT 0, is_independent INTEGER NOT NULL DEFAULT 0,
                        is_permanent INTEGER NOT NULL DEFAULT 0, active_since_utc INTEGER NULL,
                        goal_since_utc INTEGER NULL, goal_per_cycle INTEGER NOT NULL DEFAULT 0, name_language TEXT NULL);
                    CREATE TABLE sessions (
                        id INTEGER PRIMARY KEY AUTOINCREMENT, stopwatch_id TEXT NOT NULL REFERENCES stopwatches(id),
                        start_utc INTEGER NOT NULL, stop_utc INTEGER NULL);
                    CREATE TABLE settings (key TEXT PRIMARY KEY NOT NULL, value TEXT NOT NULL);
                    CREATE TABLE goal_changes (
                        id INTEGER PRIMARY KEY AUTOINCREMENT, stopwatch_id TEXT NOT NULL REFERENCES stopwatches(id),
                        changed_utc INTEGER NOT NULL, previous_goal_seconds INTEGER NULL);
                    CREATE TABLE stopwatch_names (
                        stopwatch_id TEXT NOT NULL REFERENCES stopwatches(id), language TEXT NOT NULL, name TEXT NOT NULL,
                        PRIMARY KEY (stopwatch_id, language));
                    INSERT INTO stopwatches VALUES ('a', 'English', '#2F6FEB', 18000, 'Ctrl+F1', 0, 0, 0, 1, 1000, NULL, 0, 'en');
                    INSERT INTO sessions (stopwatch_id, start_utc, stop_utc) VALUES ('a', 1000, 2000);
                    PRAGMA user_version = 7;
                    """;
                command.ExecuteNonQuery();
            }

            var database = new SqliteDatabase(path);

            Assert.Equal(SqliteDatabase.LatestSchemaVersion, database.GetSchemaVersion());
            Assert.NotNull(database.BackupPath);
            Assert.Equal("English", Assert.Single(new SqliteStopwatchRepository(database).GetAll()).Name);
            Assert.NotNull(new SqliteSessionRepository(database).GetLatest());

            using var check = database.OpenConnection();
            using var command2 = check.CreateCommand();
            command2.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name IN ('companies','company_stopwatches','invoice_placeholders','invoices','invoice_days','invoice_lines','invoice_line_sources')";
            Assert.Equal(7L, Convert.ToInt64(command2.ExecuteScalar()));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Company_RoundTripsAndOrdersBySortOrder()
    {
        var (db, companies, _) = Setup();
        using (db)
        {
            companies.Insert(NewCompany("b", 1, 99.95m));
            companies.Insert(NewCompany("a", 0) with { TemplateFile = null, TemplateName = null, TemplateSha256 = null, OutputFolder = "C:\\out", AskDestination = false });

            var all = companies.GetAll(includeDeleted: false);
            Assert.Equal(["a", "b"], all.Select(c => c.Id));
            Assert.Equal(99.95m, companies.Get("b")!.Rate);
            Assert.Equal(NewCompany("b", 1, 99.95m), companies.Get("b"));
            var a = companies.Get("a")!;
            Assert.Null(a.TemplateFile);
            Assert.False(a.AskDestination);
            Assert.Equal("C:\\out", a.OutputFolder);

            companies.Update(a with { Name = "Renamed", Rate = 7m, NextInvoiceNumber = 5 });
            Assert.Equal("Renamed", companies.Get("a")!.Name);
            Assert.Equal(5, companies.Get("a")!.NextInvoiceNumber);
            Assert.Null(companies.Get("missing"));
        }
    }

    [Fact]
    public void Company_SoftDelete_HidesFromDefaultListButKeepsData()
    {
        var (db, companies, _) = Setup();
        using (db)
        {
            companies.Insert(NewCompany("a"));
            companies.Insert(NewCompany("b", 1));

            companies.SoftDelete("a");

            Assert.Equal(["b"], companies.GetAll(includeDeleted: false).Select(c => c.Id));
            var withDeleted = companies.GetAll(includeDeleted: true);
            Assert.Equal(2, withDeleted.Count);
            Assert.True(withDeleted.Single(c => c.Id == "a").IsDeleted);
            Assert.True(companies.Get("a")!.IsDeleted);
        }
    }

    [Fact]
    public void Company_SoftDelete_ReleasesStopwatches()
    {
        var (db, companies, _) = Setup();
        using (db)
        {
            companies.Insert(NewCompany("a"));
            companies.Insert(NewCompany("b", 1));
            companies.SetAssignedStopwatches("a", ["s1", "s2"]);

            companies.SoftDelete("a");

            Assert.Empty(companies.GetStopwatchOwners());
            companies.SetAssignedStopwatches("b", ["s1"]);
            Assert.Equal("b", companies.GetStopwatchOwners()["s1"]);
        }
    }

    [Fact]
    public void SetAssignedStopwatches_ReplacesAndReportsOwners()
    {
        var (db, companies, _) = Setup();
        using (db)
        {
            companies.Insert(NewCompany("a"));
            companies.Insert(NewCompany("b", 1));

            companies.SetAssignedStopwatches("a", ["s1", "s2"]);
            companies.SetAssignedStopwatches("a", ["s2", "s3"]);
            companies.SetAssignedStopwatches("b", ["s1"]);

            Assert.Equal(new HashSet<string> { "s2", "s3" }, companies.GetAssignedStopwatchIds("a"));
            Assert.Equal(new HashSet<string> { "s1" }, companies.GetAssignedStopwatchIds("b"));
            var owners = companies.GetStopwatchOwners();
            Assert.Equal("a", owners["s2"]);
            Assert.Equal("b", owners["s1"]);
        }
    }

    [Fact]
    public void SetAssignedStopwatches_Conflict_ThrowsAndChangesNothing()
    {
        var (db, companies, _) = Setup();
        using (db)
        {
            companies.Insert(NewCompany("a"));
            companies.Insert(NewCompany("b", 1));
            companies.SetAssignedStopwatches("a", ["s1"]);
            companies.SetAssignedStopwatches("b", ["s2"]);

            var ex = Assert.Throws<InvalidOperationException>(() => companies.SetAssignedStopwatches("b", ["s3", "s1"]));

            Assert.Contains("s1", ex.Message);
            Assert.Equal(new HashSet<string> { "s2" }, companies.GetAssignedStopwatchIds("b"));
            Assert.Equal(new HashSet<string> { "s1" }, companies.GetAssignedStopwatchIds("a"));
        }
    }

    [Fact]
    public void Placeholders_RoundTrip_IncludingKindHiddenAndReplaceAll()
    {
        var (db, companies, _) = Setup();
        using (db)
        {
            companies.Insert(NewCompany("a"));
            companies.SavePlaceholders("a",
            [
                new PlaceholderDefinition(0, "a", "second", PlaceholderKind.Script, "return 1;", true, 1),
                new PlaceholderDefinition(0, "a", "first", PlaceholderKind.Static, "Hello", false, 0),
            ]);

            var saved = companies.GetPlaceholders("a");
            Assert.Equal(["first", "second"], saved.Select(p => p.Alias));
            Assert.Equal(PlaceholderKind.Static, saved[0].Kind);
            Assert.False(saved[0].Hidden);
            Assert.Equal("Hello", saved[0].Value);
            Assert.Equal(PlaceholderKind.Script, saved[1].Kind);
            Assert.True(saved[1].Hidden);
            Assert.All(saved, p => Assert.True(p.Id > 0));

            companies.SavePlaceholders("a", [new PlaceholderDefinition(0, "a", "only", PlaceholderKind.Static, "", false, 0)]);

            Assert.Equal("only", Assert.Single(companies.GetPlaceholders("a")).Alias);
        }
    }

    [Fact]
    public void GetOrCreate_IsIdempotent_AndGetReturnsNullBeforeCreation()
    {
        var (db, companies, invoices) = Setup();
        using (db)
        {
            companies.Insert(NewCompany("a"));
            var period = new InvoicePeriod(2026, 11);
            Assert.Null(invoices.Get("a", period));

            var first = invoices.GetOrCreate("a", period);
            var second = invoices.GetOrCreate("a", period);

            Assert.Equal(first.Id, second.Id);
            Assert.Equal(InvoiceStatus.Pending, first.Status);
            Assert.Null(first.Number);
            Assert.Equal(first, invoices.Get("a", period));
            Assert.Single(invoices.GetForCompany("a"));
        }
    }

    [Fact]
    public void ReplaceDay_RoundTripsMergedSourcesAndNotes_OrderedByDate()
    {
        var (db, companies, invoices) = Setup();
        using (db)
        {
            companies.Insert(NewCompany("a"));
            var invoice = invoices.GetOrCreate("a", new InvoicePeriod(2026, 11));

            invoices.ReplaceDay(invoice.Id, Day(5, true, Line(5, 90, "merged", ("s2", "Two"), ("s1", "One")), Line(5, 30, "")));
            invoices.ReplaceDay(invoice.Id, Day(2, false, Line(2, 15, "x", ("s1", "One"))));

            var days = invoices.GetStoredDays(invoice.Id);
            Assert.Equal([new DateOnly(2026, 11, 2), new DateOnly(2026, 11, 5)], days.Select(d => d.Date));
            Assert.False(days[0].Edited);
            Assert.True(days[1].Edited);
            var lines = days[1].Lines;
            Assert.Equal(2, lines.Count);
            Assert.Equal(90, lines[0].Minutes);
            Assert.Equal("merged", lines[0].Note);
            Assert.Equal(["s2", "s1"], lines[0].Sources.Select(s => s.StopwatchId));
            Assert.Equal(["Two", "One"], lines[0].Sources.Select(s => s.StopwatchName));
            Assert.True(lines[0].IsMerged);
            Assert.Equal(30, lines[1].Minutes);
            Assert.Empty(lines[1].Sources);

            // Replacing a day replaces its lines.
            invoices.ReplaceDay(invoice.Id, Day(5, true, Line(5, 10, "new", ("s1", "One"))));
            var replaced = invoices.GetStoredDays(invoice.Id).Single(d => d.Date.Day == 5);
            Assert.Equal(10, Assert.Single(replaced.Lines).Minutes);
        }
    }

    [Fact]
    public void ReplaceDays_RoundTripsMovesAndKeepsAnEmptyEditedDay()
    {
        var (db, companies, invoices) = Setup();
        using (db)
        {
            companies.Insert(NewCompany("a"));
            var invoice = invoices.GetOrCreate("a", new InvoicePeriod(2026, 11));
            var moved = Line(2, 720, "work", ("s1", "One")) with
            {
                MovedIn = [new InvoiceLineMove(new DateOnly(2026, 11, 3), 240), new InvoiceLineMove(new DateOnly(2026, 11, 4), 60)],
            };

            invoices.ReplaceDays(invoice.Id, [Day(2, true, moved, Line(2, 30, "")), Day(3, true)]);

            var days = invoices.GetStoredDays(invoice.Id);
            Assert.Equal(2, days.Count);
            Assert.Equal(
                [new InvoiceLineMove(new DateOnly(2026, 11, 3), 240), new InvoiceLineMove(new DateOnly(2026, 11, 4), 60)],
                days[0].Lines[0].MovedIn);
            Assert.Empty(days[0].Lines[1].MovedIn);
            Assert.True(days[1].Edited);
            Assert.Empty(days[1].Lines);

            // Replacing the day replaces its moves; deleting it removes them.
            invoices.ReplaceDay(invoice.Id, Day(2, true, Line(2, 10, "new", ("s1", "One"))));
            Assert.Empty(invoices.GetStoredDays(invoice.Id)[0].Lines[0].MovedIn);
            invoices.ReplaceDay(invoice.Id, Day(2, true, moved));
            invoices.DeleteDay(invoice.Id, new DateOnly(2026, 11, 2));
            using var connection = db.Database.OpenConnection();
            using var count = connection.CreateCommand();
            count.CommandText = "SELECT COUNT(*) FROM invoice_line_moves";
            Assert.Equal(0L, Convert.ToInt64(count.ExecuteScalar()));
        }
    }

    [Fact]
    public void ReplaceDay_WithNoLines_StoresAnEmptyDay()
    {
        var (db, companies, invoices) = Setup();
        using (db)
        {
            companies.Insert(NewCompany("a"));
            var invoice = invoices.GetOrCreate("a", new InvoicePeriod(2026, 11));

            invoices.ReplaceDay(invoice.Id, Day(3, true));

            var day = Assert.Single(invoices.GetStoredDays(invoice.Id));
            Assert.Empty(day.Lines);
        }
    }

    [Fact]
    public void DeleteDay_RemovesOnlyThatDay()
    {
        var (db, companies, invoices) = Setup();
        using (db)
        {
            companies.Insert(NewCompany("a"));
            var invoice = invoices.GetOrCreate("a", new InvoicePeriod(2026, 11));
            invoices.ReplaceDay(invoice.Id, Day(1, true, Line(1, 10, "", ("s1", "One"))));
            invoices.ReplaceDay(invoice.Id, Day(2, true, Line(2, 20, "", ("s1", "One"))));

            invoices.DeleteDay(invoice.Id, new DateOnly(2026, 11, 1));

            var day = Assert.Single(invoices.GetStoredDays(invoice.Id));
            Assert.Equal(2, day.Date.Day);
            Assert.Equal(20, Assert.Single(day.Lines).Minutes);
        }
    }

    [Fact]
    public void MarkGenerated_StoresTheFileWithoutAssigningANumber()
    {
        var (db, companies, invoices) = Setup();
        using (db)
        {
            companies.Insert(NewCompany("a") with { NextInvoiceNumber = 7 });
            var nov = invoices.GetOrCreate("a", new InvoicePeriod(2026, 11));
            var when = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

            invoices.MarkGenerated(nov.Id, "C:\a.pdf", when, "h1");
            invoices.MarkGenerated(nov.Id, "C:\b.pdf", when.AddHours(1), "h2");

            Assert.Equal(7, companies.Get("a")!.NextInvoiceNumber);
            var stored = invoices.Get("a", new InvoicePeriod(2026, 11))!;
            Assert.Null(stored.Number);
            Assert.Equal("C:\b.pdf", stored.FilePath);
            Assert.Equal("h2", stored.GeneratedInputHash);
            Assert.Equal(when.AddHours(1), stored.GeneratedUtc);
        }
    }

    [Fact]
    public void MarkSent_AssignsTheNumberOnceAndKeepsItAfterPending()
    {
        var (db, companies, invoices) = Setup();
        using (db)
        {
            companies.Insert(NewCompany("a") with { NextInvoiceNumber = 7 });
            var nov = invoices.GetOrCreate("a", new InvoicePeriod(2026, 11));
            var dec = invoices.GetOrCreate("a", new InvoicePeriod(2026, 12));
            var when = new DateTimeOffset(2026, 12, 2, 8, 0, 0, TimeSpan.Zero);

            invoices.MarkSent(nov.Id, when, "{}", []);
            Assert.Equal(7, invoices.Get("a", new InvoicePeriod(2026, 11))!.Number);
            Assert.Equal(8, companies.Get("a")!.NextInvoiceNumber);

            invoices.MarkPending(nov.Id);
            invoices.MarkSent(nov.Id, when.AddHours(1), "{}", []);
            Assert.Equal(7, invoices.Get("a", new InvoicePeriod(2026, 11))!.Number);
            Assert.Equal(8, companies.Get("a")!.NextInvoiceNumber);

            invoices.MarkSent(dec.Id, when, "{}", []);
            Assert.Equal(8, invoices.Get("a", new InvoicePeriod(2026, 12))!.Number);
            Assert.Equal(9, companies.Get("a")!.NextInvoiceNumber);
        }
    }

    [Fact]
    public void MarkSent_FreezesGivenDays_WithoutOverwritingEditedOnes()
    {
        var (db, companies, invoices) = Setup();
        using (db)
        {
            companies.Insert(NewCompany("a"));
            var invoice = invoices.GetOrCreate("a", new InvoicePeriod(2026, 11));
            invoices.ReplaceDay(invoice.Id, Day(1, true, Line(1, 10, "mine", ("s1", "One"))));
            var sent = new DateTimeOffset(2026, 12, 2, 8, 0, 0, TimeSpan.Zero);

            invoices.MarkSent(invoice.Id, sent, "{\"x\":1}",
            [
                Day(1, true, Line(1, 999, "live", ("s1", "One"))),
                Day(2, true, Line(2, 20, "", ("s1", "One"))),
            ]);

            var after = invoices.Get("a", new InvoicePeriod(2026, 11))!;
            Assert.Equal(InvoiceStatus.Sent, after.Status);
            Assert.Equal(sent, after.SentUtc);
            Assert.Equal("{\"x\":1}", after.SnapshotJson);
            var days = invoices.GetStoredDays(invoice.Id);
            Assert.Equal(2, days.Count);
            Assert.True(days[0].Edited);
            Assert.Equal(10, Assert.Single(days[0].Lines).Minutes);
            Assert.Equal("mine", days[0].Lines[0].Note);
            Assert.False(days[1].Edited);
            Assert.Equal(20, Assert.Single(days[1].Lines).Minutes);
        }
    }

    [Fact]
    public void MarkPending_RemovesOnlyNonEditedDaysAndClearsSentData()
    {
        var (db, companies, invoices) = Setup();
        using (db)
        {
            companies.Insert(NewCompany("a"));
            var invoice = invoices.GetOrCreate("a", new InvoicePeriod(2026, 11));
            invoices.ReplaceDay(invoice.Id, Day(1, true, Line(1, 10, "mine", ("s1", "One"))));
            invoices.MarkSent(invoice.Id, DateTimeOffset.UtcNow, "{}", [Day(2, false, Line(2, 20, "", ("s1", "One")))]);

            invoices.MarkPending(invoice.Id);

            var after = invoices.Get("a", new InvoicePeriod(2026, 11))!;
            Assert.Equal(InvoiceStatus.Pending, after.Status);
            Assert.Null(after.SentUtc);
            Assert.Null(after.SnapshotJson);
            var day = Assert.Single(invoices.GetStoredDays(invoice.Id));
            Assert.True(day.Edited);
            Assert.Equal(1, day.Date.Day);
            Assert.Equal("mine", Assert.Single(day.Lines).Note);
        }
    }

    [Fact]
    public void MarkPaid_StoresThePaidTimeAndMarkUnpaidGoesBackToSent()
    {
        var (db, companies, invoices) = Setup();
        using (db)
        {
            companies.Insert(NewCompany("a"));
            var invoice = invoices.GetOrCreate("a", new InvoicePeriod(2026, 11));
            var sent = DateTimeOffset.FromUnixTimeMilliseconds(1_700_000_000_000);
            var paid = sent.AddDays(3);
            invoices.MarkSent(invoice.Id, sent, "{\"x\":1}", []);

            invoices.MarkPaid(invoice.Id, paid);

            var after = invoices.Get("a", new InvoicePeriod(2026, 11))!;
            Assert.Equal(InvoiceStatus.Paid, after.Status);
            Assert.Equal(paid, after.PaidUtc);
            Assert.Equal(sent, after.SentUtc);
            Assert.Equal("{\"x\":1}", after.SnapshotJson);

            invoices.MarkUnpaid(invoice.Id);

            after = invoices.Get("a", new InvoicePeriod(2026, 11))!;
            Assert.Equal(InvoiceStatus.Sent, after.Status);
            Assert.Null(after.PaidUtc);
            Assert.Equal(sent, after.SentUtc);
            Assert.Equal(1, after.Number);
        }
    }

    [Fact]
    public void Migration_V18ToV19_KeepsInvoicesWithTheirDataAndAllowsPaid()
    {
        var folder = Path.Combine(Path.GetTempPath(), "wowstopwatcher-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "v18.db");
        try
        {
            using (var created = new TempDatabase())
            {
                File.Copy(created.Database.Path, path);
            }

            using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    PRAGMA foreign_keys = OFF;
                    ALTER TABLE companies DROP COLUMN sent_folder;
                    DROP TABLE invoices;
                    CREATE TABLE invoices (
                        id INTEGER PRIMARY KEY, company_id TEXT NOT NULL REFERENCES companies(id), year INTEGER NOT NULL,
                        month INTEGER NOT NULL, status TEXT NOT NULL CHECK (status IN ('pending','sent')), number INTEGER NULL, file_path TEXT NULL,
                        generated_utc INTEGER NULL, generated_input_hash TEXT NULL, sent_utc INTEGER NULL, snapshot_json TEXT NULL,
                        reported_minutes INTEGER NULL CHECK (reported_minutes > 0), services_json TEXT NULL,
                        UNIQUE (company_id, year, month));
                    INSERT INTO companies (id, name, color, sort_order, file_name_pattern, created_utc) VALUES ('a', 'ACME', '#2F6FEB', 0, 'x', 1000);
                    INSERT INTO invoices (id, company_id, year, month, status, number, sent_utc, snapshot_json, reported_minutes, services_json)
                        VALUES (1, 'a', 2026, 10, 'sent', 7, 5000, '{}', 90, '{"s":1}');
                    INSERT INTO invoices (id, company_id, year, month, status) VALUES (2, 'a', 2026, 11, 'pending');
                    INSERT INTO invoice_days (invoice_id, local_date, edited) VALUES (1, '2026-10-03', 1);
                    INSERT INTO invoice_lines (invoice_id, local_date, minutes, note, sort_order) VALUES (1, '2026-10-03', 30, 'x', 0);
                    PRAGMA user_version = 18;
                    """;
                command.ExecuteNonQuery();
            }

            var database = new SqliteDatabase(path);

            Assert.Equal(SqliteDatabase.LatestSchemaVersion, database.GetSchemaVersion());
            var invoices = new SqliteInvoiceRepository(database);
            var october = invoices.Get("a", new InvoicePeriod(2026, 10))!;
            Assert.Equal(InvoiceStatus.Sent, october.Status);
            Assert.Equal(7, october.Number);
            Assert.Equal(90, october.ReportedMinutes);
            Assert.Equal("{\"s\":1}", october.ServicesJson);
            Assert.Null(october.PaidUtc);
            Assert.Equal(InvoiceStatus.Pending, invoices.Get("a", new InvoicePeriod(2026, 11))!.Status);
            Assert.Equal("x", invoices.GetStoredDays(1).Single().Lines.Single().Note);

            invoices.MarkPaid(1, DateTimeOffset.FromUnixTimeMilliseconds(9000));

            Assert.Equal(InvoiceStatus.Paid, invoices.Get("a", new InvoicePeriod(2026, 10))!.Status);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void ReportedMinutes_RoundTripAndSurviveMarkPending()
    {
        var (db, companies, invoices) = Setup();
        using (db)
        {
            companies.Insert(NewCompany("a"));
            var period = new InvoicePeriod(2026, 11);
            var invoice = invoices.GetOrCreate("a", period);
            Assert.Null(invoice.ReportedMinutes);

            invoices.SetReportedMinutes(invoice.Id, 600);
            Assert.Equal(600, invoices.Get("a", period)!.ReportedMinutes);
            Assert.Equal(600, Assert.Single(invoices.GetForCompany("a")).ReportedMinutes);

            invoices.MarkSent(invoice.Id, DateTimeOffset.UtcNow, "{}", []);
            invoices.MarkPending(invoice.Id);
            Assert.Equal(600, invoices.Get("a", period)!.ReportedMinutes);

            invoices.SetReportedMinutes(invoice.Id, null);
            Assert.Null(invoices.Get("a", period)!.ReportedMinutes);
        }
    }

    [Fact]
    public void ReportedMinutes_RejectZeroAndUnknownInvoice()
    {
        var (db, companies, invoices) = Setup();
        using (db)
        {
            companies.Insert(NewCompany("a"));
            var invoice = invoices.GetOrCreate("a", new InvoicePeriod(2026, 11));

            Assert.ThrowsAny<Exception>(() => invoices.SetReportedMinutes(invoice.Id, 0));
            Assert.Throws<InvalidOperationException>(() => invoices.SetReportedMinutes(invoice.Id + 100, 5));
        }
    }

    [Fact]
    public void Company_DateFormat_RoundTrips()
    {
        var (db, companies, _) = Setup();
        using (db)
        {
            companies.Insert(NewCompany("a"));
            Assert.Null(companies.Get("a")!.DateFormat);

            companies.Update(companies.Get("a")! with { DateFormat = "dd.MM.yyyy" });
            Assert.Equal("dd.MM.yyyy", companies.Get("a")!.DateFormat);

            companies.Update(companies.Get("a")! with { DateFormat = null });
            Assert.Null(companies.Get("a")!.DateFormat);
        }
    }

    [Fact]
    public void Company_DayStartMinutes_RoundTrips()
    {
        var (db, companies, _) = Setup();
        using (db)
        {
            companies.Insert(NewCompany("a"));
            Assert.Equal(0, companies.Get("a")!.DayStartMinutes);

            companies.Update(companies.Get("a")! with { DayStartMinutes = 1200 });

            Assert.Equal(1200, companies.Get("a")!.DayStartMinutes);
            Assert.Equal(1200, companies.GetAll(includeDeleted: false).Single().DayStartMinutes);
        }
    }

    [Fact]
    public void Migration_V9ToV10_KeepsCompanies()
    {
        var folder = Path.Combine(Path.GetTempPath(), "wowstopwatcher-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "v9.db");
        try
        {
            using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    CREATE TABLE companies (
                        id TEXT PRIMARY KEY NOT NULL, name TEXT NOT NULL, color TEXT NOT NULL, sort_order INTEGER NOT NULL,
                        rate TEXT NOT NULL DEFAULT '0', currency TEXT NOT NULL DEFAULT 'USD', template_file TEXT NULL, template_name TEXT NULL,
                        template_sha256 TEXT NULL, file_name_pattern TEXT NOT NULL, ask_destination INTEGER NOT NULL DEFAULT 1, output_folder TEXT NULL,
                        next_invoice_number INTEGER NOT NULL DEFAULT 1, created_utc INTEGER NOT NULL, deleted_utc INTEGER NULL);
                    CREATE TABLE invoices (id INTEGER PRIMARY KEY, company_id TEXT NOT NULL, year INTEGER NOT NULL, month INTEGER NOT NULL, status TEXT NOT NULL, number INTEGER NULL, file_path TEXT NULL, generated_utc INTEGER NULL, generated_input_hash TEXT NULL, sent_utc INTEGER NULL, snapshot_json TEXT NULL);
                    CREATE TABLE invoice_lines (id INTEGER PRIMARY KEY);
                    INSERT INTO companies (id, name, color, sort_order, rate, currency, file_name_pattern, created_utc)
                        VALUES ('c', 'ACME', '#2F6FEB', 0, '12.5', 'EUR', 'x', 1000);
                    PRAGMA user_version = 9;
                    """;
                command.ExecuteNonQuery();
            }

            var database = new SqliteDatabase(path);

            Assert.Equal(SqliteDatabase.LatestSchemaVersion, database.GetSchemaVersion());
            var company = new SqliteCompanyRepository(database).Get("c")!;
            Assert.Equal("ACME", company.Name);
            Assert.Equal(12.5m, company.Rate);
            Assert.Equal(0, company.DayStartMinutes);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void ReplaceDay_RoundTripsTheLoggedFlag()
    {
        var (db, companies, invoices) = Setup();
        using (db)
        {
            companies.Insert(NewCompany("a"));
            var invoice = invoices.GetOrCreate("a", new InvoicePeriod(2026, 11));

            invoices.ReplaceDay(invoice.Id, Day(3, true, Line(3, 30, "", ("s1", "One")) with { Logged = true }, Line(3, 15, "x", ("s1", "One"))));

            var lines = invoices.GetStoredDays(invoice.Id).Single().Lines;
            Assert.Equal([true, false], lines.Select(l => l.Logged));
        }
    }

    [Fact]
    public void Migration_V14ToV15_AddsLoggedColumnDefaultingToFalse()
    {
        var folder = Path.Combine(Path.GetTempPath(), "wowstopwatcher-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "v14.db");
        try
        {
            using (var created = new TempDatabase())
            {
                Assert.Equal(20, SqliteDatabase.LatestSchemaVersion);
                File.Copy(created.Database.Path, path);
            }

            using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    PRAGMA foreign_keys = OFF;
                    ALTER TABLE invoice_lines DROP COLUMN logged;
                    ALTER TABLE invoice_lines DROP COLUMN service_id;
                    ALTER TABLE companies DROP COLUMN sent_folder;
                    ALTER TABLE companies DROP COLUMN default_service_kind;
                    ALTER TABLE companies DROP COLUMN default_service_name;
                    DROP TABLE company_services;
                    ALTER TABLE invoices DROP COLUMN services_json;
                    INSERT INTO invoices (id, company_id, year, month, status) VALUES (1, 'a', 2026, 11, 'pending');
                    INSERT INTO invoice_days (invoice_id, local_date, edited) VALUES (1, '2026-11-03', 1);
                    INSERT INTO invoice_lines (invoice_id, local_date, minutes, note, sort_order) VALUES (1, '2026-11-03', 30, 'x', 0);
                    PRAGMA user_version = 14;
                    """;
                command.ExecuteNonQuery();
            }

            var database = new SqliteDatabase(path);

            Assert.Equal(SqliteDatabase.LatestSchemaVersion, database.GetSchemaVersion());
            var line = new SqliteInvoiceRepository(database).GetStoredDays(1).Single().Lines.Single();
            Assert.Equal("x", line.Note);
            Assert.False(line.Logged);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Company_RoundTripsTheSentFolder()
    {
        var (db, companies, _) = Setup();
        using (db)
        {
            companies.Insert(NewCompany("a") with { SentFolder = @"C:\sent" });
            companies.Insert(NewCompany("b"));
            Assert.Equal(@"C:\sent",companies.Get("a")!.SentFolder);
            Assert.Null(companies.Get("b")!.SentFolder);

            companies.Update(companies.Get("a")! with { SentFolder = null });
            Assert.Null(companies.Get("a")!.SentFolder);
        }
    }

    [Fact]
    public void SetFilePath_ChangesOnlyThePath()
    {
        var (db, companies, invoices) = Setup();
        using (db)
        {
            companies.Insert(NewCompany("a"));
            var invoice = invoices.GetOrCreate("a", new InvoicePeriod(2026, 11));
            var generated = DateTimeOffset.FromUnixTimeMilliseconds(1_700_000_000_000);
            invoices.MarkGenerated(invoice.Id, @"C:\old.pdf", generated, "hash");

            invoices.SetFilePath(invoice.Id, @"C:\new.pdf");

            var stored = invoices.Get("a", new InvoicePeriod(2026, 11))!;
            Assert.Equal(@"C:\new.pdf",stored.FilePath);
            Assert.Equal(generated, stored.GeneratedUtc);
            Assert.Equal("hash", stored.GeneratedInputHash);
        }
    }

    [Fact]
    public void Migration_V19ToV20_AddsSentFolderColumn()
    {
        var folder = Path.Combine(Path.GetTempPath(), "wowstopwatcher-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "v19.db");
        try
        {
            using (var created = new TempDatabase())
            {
                File.Copy(created.Database.Path, path);
            }

            using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    ALTER TABLE companies DROP COLUMN sent_folder;
                    INSERT INTO companies (id, name, color, sort_order, rate, currency, file_name_pattern, ask_destination, next_invoice_number, created_utc)
                        VALUES ('a', 'A', '#fff', 0, '10', 'USD', 'x', 1, 1, 0);
                    PRAGMA user_version = 19;
                    """;
                command.ExecuteNonQuery();
            }

            var database = new SqliteDatabase(path);

            Assert.Equal(SqliteDatabase.LatestSchemaVersion, database.GetSchemaVersion());
            var company = new SqliteCompanyRepository(database).Get("a")!;
            Assert.Null(company.SentFolder);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Company_RoundTripsTheDefaultServiceName()
    {
        var (db, companies, _) = Setup();
        using (db)
        {
            companies.Insert(NewCompany("a") with { DefaultServiceName = "General" });
            Assert.Equal("General", companies.Get("a")!.DefaultServiceName);

            companies.Update(companies.Get("a")! with { DefaultServiceName = null });
            Assert.Null(companies.Get("a")!.DefaultServiceName);
        }
    }

    [Fact]
    public void Company_RoundTripsTheDefaultServiceKind()
    {
        var (db, companies, _) = Setup();
        using (db)
        {
            companies.Insert(NewCompany("a") with { DefaultServiceName = "return 'x'", DefaultServiceKind = PlaceholderKind.Script });
            Assert.Equal(PlaceholderKind.Script, companies.Get("a")!.DefaultServiceKind);

            companies.Update(companies.Get("a")! with { DefaultServiceKind = PlaceholderKind.Static });
            Assert.Equal(PlaceholderKind.Static, companies.Get("a")!.DefaultServiceKind);
        }
    }

    [Fact]
    public void Services_RoundTripAndChangeTheKind()
    {
        var (db, companies, _) = Setup();
        using (db)
        {
            companies.Insert(NewCompany("a"));
            companies.AddService(new CompanyService("s1", "a", "Testing", 0));
            companies.AddService(new CompanyService("s2", "a", "return 'x'", 1, false, PlaceholderKind.Script));
            Assert.Equal([PlaceholderKind.Static, PlaceholderKind.Script], companies.GetServices("a", true).Select(s => s.Kind));

            companies.SetServiceKind("s1", PlaceholderKind.Script);
            Assert.Equal([PlaceholderKind.Script, PlaceholderKind.Script], companies.GetServices("a", true).Select(s => s.Kind));
        }
    }

    [Fact]
    public void Services_AddRenameReorderAndSoftDelete()
    {
        var (db, companies, _) = Setup();
        using (db)
        {
            companies.Insert(NewCompany("a"));
            companies.Insert(NewCompany("b", 1));
            companies.AddService(new CompanyService("s1", "a", "Testing", 0));
            companies.AddService(new CompanyService("s2", "a", "Dev", 1));
            companies.AddService(new CompanyService("s3", "b", "Other", 0));

            Assert.Equal(["Testing", "Dev"], companies.GetServices("a", false).Select(s => s.Name));

            companies.RenameService("s2", "Development");
            companies.ReorderServices("a", ["s2", "s1"]);
            Assert.Equal(["Development", "Testing"], companies.GetServices("a", false).Select(s => s.Name));

            companies.DeleteService("s1");
            Assert.Equal(["Development"], companies.GetServices("a", false).Select(s => s.Name));
            var all = companies.GetServices("a", true);
            Assert.Equal([("Development", false), ("Testing", true)], all.Select(s => (s.Name, s.IsDeleted)));
            Assert.Equal(["Other"], companies.GetServices("b", true).Select(s => s.Name));
        }
    }

    [Fact]
    public void ReplaceDay_RoundTripsTheServiceId()
    {
        var (db, companies, invoices) = Setup();
        using (db)
        {
            companies.Insert(NewCompany("a"));
            var invoice = invoices.GetOrCreate("a", new InvoicePeriod(2026, 11));

            invoices.ReplaceDay(invoice.Id, Day(3, true, Line(3, 30, "x", ("s1", "One")) with { ServiceId = "svc" }, Line(3, 15, "y", ("s1", "One"))));

            var lines = invoices.GetStoredDays(invoice.Id).Single().Lines;
            Assert.Equal(["svc", null], lines.Select(l => l.ServiceId));
        }
    }

    [Fact]
    public void Migration_V15ToV16_AddsServicesAndKeepsLines()
    {
        var folder = Path.Combine(Path.GetTempPath(), "wowstopwatcher-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "v15.db");
        try
        {
            using (var created = new TempDatabase())
            {
                File.Copy(created.Database.Path, path);
            }

            using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    PRAGMA foreign_keys = OFF;
                    ALTER TABLE invoice_lines DROP COLUMN service_id;
                    ALTER TABLE companies DROP COLUMN sent_folder;
                    ALTER TABLE companies DROP COLUMN default_service_kind;
                    ALTER TABLE companies DROP COLUMN default_service_name;
                    DROP TABLE company_services;
                    ALTER TABLE invoices DROP COLUMN services_json;
                    INSERT INTO invoices (id, company_id, year, month, status) VALUES (1, 'a', 2026, 11, 'pending');
                    INSERT INTO invoice_days (invoice_id, local_date, edited) VALUES (1, '2026-11-03', 1);
                    INSERT INTO invoice_lines (invoice_id, local_date, minutes, note, sort_order) VALUES (1, '2026-11-03', 30, 'x', 0);
                    PRAGMA user_version = 15;
                    """;
                command.ExecuteNonQuery();
            }

            var database = new SqliteDatabase(path);

            Assert.Equal(SqliteDatabase.LatestSchemaVersion, database.GetSchemaVersion());
            var line = new SqliteInvoiceRepository(database).GetStoredDays(1).Single().Lines.Single();
            Assert.Equal("x", line.Note);
            Assert.Null(line.ServiceId);
            Assert.Empty(new SqliteCompanyRepository(database).GetServices("a", true));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Migration_V16ToV17_AddsServicesJsonAndKeepsInvoices()
    {
        var folder = Path.Combine(Path.GetTempPath(), "wowstopwatcher-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "v16.db");
        try
        {
            using (var created = new TempDatabase())
            {
                File.Copy(created.Database.Path, path);
            }

            using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    PRAGMA foreign_keys = OFF;
                    ALTER TABLE company_services DROP COLUMN kind;
                    ALTER TABLE companies DROP COLUMN sent_folder;
                    ALTER TABLE companies DROP COLUMN default_service_kind;
                    ALTER TABLE invoices DROP COLUMN services_json;
                    INSERT INTO invoices (id, company_id, year, month, status) VALUES (1, 'a', 2026, 11, 'pending');
                    PRAGMA user_version = 16;
                    """;
                command.ExecuteNonQuery();
            }

            var database = new SqliteDatabase(path);

            Assert.Equal(SqliteDatabase.LatestSchemaVersion, database.GetSchemaVersion());
            var repository = new SqliteInvoiceRepository(database);
            var invoice = repository.GetForCompany("a").Single();
            Assert.Null(invoice.ServicesJson);
            repository.SetServicesJson(invoice.Id, "{}");
            Assert.Equal("{}", repository.GetForCompany("a").Single().ServicesJson);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Migration_V17ToV18_AddsServiceKindsDefaultingToStatic()
    {
        var folder = Path.Combine(Path.GetTempPath(), "wowstopwatcher-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "v17.db");
        try
        {
            using (var created = new TempDatabase())
            {
                File.Copy(created.Database.Path, path);
            }

            using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    PRAGMA foreign_keys = OFF;
                    ALTER TABLE company_services DROP COLUMN kind;
                    ALTER TABLE companies DROP COLUMN sent_folder;
                    ALTER TABLE companies DROP COLUMN default_service_kind;
                    INSERT INTO companies (id, name, color, sort_order, rate, currency, file_name_pattern, ask_destination, next_invoice_number, created_utc, default_service_name)
                        VALUES ('a', 'A', '#2F6FEB', 0, '10', 'EUR', 'x', 1, 1, 0, 'General');
                    INSERT INTO company_services (id, company_id, name, sort_order, is_deleted) VALUES ('s1', 'a', 'Testing', 0, 0);
                    PRAGMA user_version = 17;
                    """;
                command.ExecuteNonQuery();
            }

            var database = new SqliteDatabase(path);

            Assert.Equal(SqliteDatabase.LatestSchemaVersion, database.GetSchemaVersion());
            var companies = new SqliteCompanyRepository(database);
            var company = companies.Get("a")!;
            Assert.Equal("General", company.DefaultServiceName);
            Assert.Equal(PlaceholderKind.Static, company.DefaultServiceKind);
            Assert.Equal(PlaceholderKind.Static, companies.GetServices("a", true).Single().Kind);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
