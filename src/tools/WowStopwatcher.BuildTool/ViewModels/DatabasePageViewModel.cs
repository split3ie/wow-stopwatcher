using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WowStopwatcher.BuildTool.Database;
using WowStopwatcher.Core.Security;
using WowStopwatcher.Data;

namespace WowStopwatcher.BuildTool.ViewModels;

/// <summary>The "Database" navigation item: open a database, change its schema version, inspect it from VS Code.</summary>
public sealed partial class DatabasePageViewModel : NavPageViewModel, IDisposable
{
    private readonly PlainCopyStore _copy = new();
    private DatabaseKey? _key;

    public DatabasePageViewModel()
    {
        string? path = null;
        try
        {
            path = new DatabaseLocation().ResolveDatabasePath();
        }
        catch (Exception ex) when (ex is DatabaseOpenException or IOException or UnauthorizedAccessException)
        {
            // Fall back to the default path below.
        }

        _path = path ?? SqliteDatabase.DefaultPath;
        AvailableVersions = Enumerable.Range(1, SqliteDatabase.LatestSchemaVersion).ToArray();
        _selectedVersion = SqliteDatabase.LatestSchemaVersion;
    }

    public override string Title => "Database";

    /// <summary>Set by the window: puts text on the clipboard.</summary>
    public Func<string, Task>? CopyToClipboard { get; set; }

    /// <summary>Set by the window: lets the user pick a database file; null when cancelled.</summary>
    public Func<Task<string?>>? PickFile { get; set; }

    /// <summary>Set by the window: lets the user choose where to save a file (suggested name); null when cancelled.</summary>
    public Func<string, Task<string?>>? PickSaveFile { get; set; }

    /// <summary>Set by the window: asks for confirmation (title, text, confirm button text).</summary>
    public Func<string, string, string, Task<bool>>? Confirm { get; set; }

    public int[] AvailableVersions { get; }

    public string SupportedText => $"app supports v{SqliteDatabase.LatestSchemaVersion}";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenCommand))]
    private string _path;

    [ObservableProperty]
    private string _recoveryCode = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle), nameof(NeedsCode))]
    [NotifyCanExecuteChangedFor(nameof(OpenCommand), nameof(UnlockCommand), nameof(CloseCommand), nameof(ChangeVersionCommand), nameof(OpenInVsCodeCommand), nameof(RefreshCopyCommand), nameof(CopyUriCommand), nameof(BrowseSaveAsCommand), nameof(OpenSavedCommand))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsCode))]
    [NotifyCanExecuteChangedFor(nameof(UnlockCommand), nameof(CloseCommand))]
    private bool _codeRequested;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ChangeVersionText), nameof(CanChangeVersion), nameof(IsDowngrade))]
    [NotifyCanExecuteChangedFor(nameof(ChangeVersionCommand))]
    private int _selectedVersion;

    [ObservableProperty]
    private string _saveAsPath = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSaved))]
    [NotifyCanExecuteChangedFor(nameof(OpenSavedCommand))]
    private string _savedPath = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasErrorMessage))]
    private string _errorMessage = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    private string _message = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBackup))]
    private string _backupPath = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCopy))]
    private string _copyPath = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOpen), nameof(EncryptedText), nameof(SchemaText), nameof(ChangeVersionText), nameof(CanChangeVersion), nameof(DatabaseIdText), nameof(HasDatabaseId), nameof(IsDowngrade))]
    [NotifyCanExecuteChangedFor(nameof(CloseCommand), nameof(ChangeVersionCommand), nameof(OpenInVsCodeCommand), nameof(RefreshCopyCommand), nameof(CopyUriCommand))]
    private DatabaseFileInfo? _info;

    [ObservableProperty]
    private string _openedPath = "";

    public bool IsIdle => !IsBusy;

    public bool NeedsCode => CodeRequested && !IsBusy;

    public bool IsOpen => Info?.SchemaVersion is not null;

    public bool HasErrorMessage => ErrorMessage.Length > 0;

    public bool HasMessage => Message.Length > 0;

    public bool HasBackup => BackupPath.Length > 0;

    public bool HasCopy => CopyPath.Length > 0;

    public bool HasSaved => SavedPath.Length > 0;

    /// <summary>The selected version is below the opened database's version: the change writes a new file.</summary>
    public bool IsDowngrade => Info?.SchemaVersion is { } v && SelectedVersion < v;

    public string EncryptedText => Info?.Format == DatabaseFileFormat.Encrypted ? "Yes" : "No";

    public string SchemaText => Info?.SchemaVersion is { } v ? $"v{v} ({SupportedText})" : "";

    public string DatabaseIdText => Info?.DatabaseId?.ToString() ?? "unknown";

    public bool HasDatabaseId => Info?.DatabaseId is not null;

    public string ChangeVersionText => Info?.SchemaVersion is { } v && v != SelectedVersion
        ? (SelectedVersion > v ? $"Upgrade to v{SelectedVersion}" : $"Downgrade to v{SelectedVersion}")
        : $"Already at v{SelectedVersion}";

    public bool CanChangeVersion => Info?.SchemaVersion is { } v && v != SelectedVersion && v <= SqliteDatabase.LatestSchemaVersion;

    partial void OnInfoChanged(DatabaseFileInfo? value)
    {
        if (value?.SchemaVersion is { } v && v is >= 1 and <= SqliteDatabase.LatestSchemaVersion)
        {
            SelectedVersion = v;
        }

        UpdateSaveAsPath();
    }

    partial void OnSelectedVersionChanged(int value) => UpdateSaveAsPath();

    private void UpdateSaveAsPath()
    {
        if (OpenedPath.Length > 0 && IsDowngrade)
        {
            SaveAsPath = DefaultSavePath(OpenedPath, SelectedVersion);
        }
    }

    private static string DefaultSavePath(string path, int version)
    {
        var folder = System.IO.Path.GetDirectoryName(path) ?? "";
        var name = System.IO.Path.GetFileNameWithoutExtension(path);
        var ext = System.IO.Path.GetExtension(path);
        return System.IO.Path.Combine(folder, $"{name}_v{version}{ext}");
    }

    partial void OnRecoveryCodeChanged(string value) => UnlockCommand.NotifyCanExecuteChanged();

    [RelayCommand(CanExecute = nameof(CanOpen))]
    private async Task OpenAsync()
    {
        CloseDatabase();
        var path = Path.Trim().Trim('"');
        IsBusy = true;
        try
        {
            var result = await Task.Run(() => Load(path));
            Apply(path, result);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanOpen() => !IsBusy && !string.IsNullOrWhiteSpace(Path);

    [RelayCommand(CanExecute = nameof(CanUnlock))]
    private async Task UnlockAsync()
    {
        var path = OpenedPath;
        var code = RecoveryCode;
        IsBusy = true;
        try
        {
            var result = await Task.Run(() =>
            {
                try
                {
                    var lookup = DatabaseMaintenance.FindKey(path, code);
                    return lookup.Status == DatabaseKeyStatus.Found ? Load(path, lookup) : new LoadResult(null, null, lookup);
                }
                catch (DatabaseOpenException ex)
                {
                    return new LoadResult(null, null, null, ex.Message);
                }
            });
            Apply(path, result);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanUnlock() => !IsBusy && CodeRequested && RecoveryCode.Trim().Length > 0;

    [RelayCommand]
    private async Task BrowseAsync()
    {
        var file = PickFile is null ? null : await PickFile();
        if (file is not null)
        {
            Path = file;
        }
    }

    [RelayCommand(CanExecute = nameof(CanClose))]
    private void Close()
    {
        CloseDatabase();
        Message = "";
        ErrorMessage = "";
    }

    private bool CanClose() => !IsBusy && (Info is not null || CodeRequested);

    [RelayCommand(CanExecute = nameof(CanChange))]
    private async Task ChangeVersionAsync()
    {
        if (Info?.SchemaVersion is not { } current || current == SelectedVersion)
        {
            return;
        }

        var target = SelectedVersion;
        var path = OpenedPath;
        ErrorMessage = "";
        Message = "";
        BackupPath = "";
        SavedPath = "";
        if (target < current)
        {
            await DowngradeToCopyAsync(path, current, target);
            return;
        }

        if (RunningAppCheck.IsAppRunning())
        {
            ErrorMessage = "Close WowStopwatcher first. The database cannot be changed while the app is running.";
            return;
        }

        // The plain copy is stale after a change.
        _copy.Delete();
        CopyPath = "";
        var key = _key;
        IsBusy = true;
        try
        {
            MigrationResult? migrated = null;
            try
            {
                migrated = await Task.Run(() => DatabaseMaintenance.Migrate(path, key, target));
            }
            catch (Exception ex) when (ex is ArgumentException or DatabaseOpenException or InvalidDataException or IOException)
            {
                ErrorMessage = ex.Message;
            }

            Info = await Task.Run(() => DatabaseMaintenance.Inspect(path, key));
            if (migrated is not null)
            {
                BackupPath = migrated.BackupPath;
                Message = $"Schema changed from v{migrated.FromVersion} to v{migrated.ToVersion}.";
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanChange() => !IsBusy && CanChangeVersion;

    private async Task DowngradeToCopyAsync(string path, int current, int target)
    {
        var file = SaveAsPath.Trim().Trim('"');
        if (file.Length == 0)
        {
            ErrorMessage = "Choose where to save the copy.";
            return;
        }

        if (Confirm is not null)
        {
            var ok = await Confirm(
                $"Save a v{target} copy?",
                $"The opened database (v{current}) is not changed. A new database at v{target} is written to {file}. "
                + "Data added by newer versions (for example paid invoices become sent, services, sent folders and more) is not in the copy.",
                $"Save v{target} copy");
            if (!ok)
            {
                return;
            }
        }

        var key = _key;
        IsBusy = true;
        try
        {
            try
            {
                var saved = await Task.Run(() => DatabaseMaintenance.DowngradeToCopy(path, key, target, file));
                SavedPath = saved;
                Message = $"Saved v{target} copy to {saved}";
            }
            catch (IOException ex) when (File.Exists(file))
            {
                ErrorMessage = $"{ex.Message} Choose another name.";
            }
            catch (Exception ex) when (ex is ArgumentException or DatabaseOpenException or InvalidDataException or IOException or UnauthorizedAccessException)
            {
                ErrorMessage = ex.Message;
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task BrowseSaveAsAsync()
    {
        var file = PickSaveFile is null ? null : await PickSaveFile(System.IO.Path.GetFileName(DefaultSavePath(OpenedPath, SelectedVersion)));
        if (file is not null)
        {
            SaveAsPath = file;
        }
    }

    [RelayCommand]
    private Task CopySavedPathAsync() => CopyAsync(SavedPath);

    [RelayCommand(CanExecute = nameof(CanOpenSaved))]
    private async Task OpenSavedAsync()
    {
        Path = SavedPath;
        await OpenAsync();
    }

    private bool CanOpenSaved() => !IsBusy && HasSaved;

    [RelayCommand]
    private Task CopyBackupPathAsync() => CopyAsync(BackupPath);

    [RelayCommand]
    private Task CopyCopyPathAsync() => CopyAsync(CopyPath);

    [RelayCommand(CanExecute = nameof(CanUseDatabase))]
    private async Task OpenInVsCodeAsync()
    {
        ErrorMessage = "";
        Message = "";
        IsBusy = true;
        try
        {
            if (!HasCopy && !await MakeCopyAsync())
            {
                return;
            }

            var file = CopyPath;
            if (await Task.Run(() => VsCodeLauncher.TryOpen(file)))
            {
                Message = "Opened the plain copy in VS Code.";
            }
            else
            {
                ErrorMessage = $"VS Code could not be started. Open this file manually: {file}";
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanUseDatabase))]
    private async Task RefreshCopyAsync()
    {
        ErrorMessage = "";
        Message = "";
        IsBusy = true;
        try
        {
            if (await MakeCopyAsync())
            {
                Message = "The plain copy was recreated.";
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanUseDatabase))]
    private async Task CopyUriAsync()
    {
        ErrorMessage = "";
        try
        {
            await CopyAsync(DatabaseMaintenance.ConnectionUri(OpenedPath, _key));
            Message = Info?.Format == DatabaseFileFormat.Encrypted
                ? "Connection URI copied. It contains the database key: do not share it."
                : "Connection string copied.";
        }
        catch (Exception ex) when (ex is ArgumentException or IOException)
        {
            ErrorMessage = ex.Message;
        }
    }

    private bool CanUseDatabase() => !IsBusy && IsOpen;

    private async Task<bool> MakeCopyAsync()
    {
        var path = OpenedPath;
        var key = _key;
        try
        {
            CopyPath = await Task.Run(() => _copy.Create(path, key));
            return true;
        }
        catch (Exception ex) when (ex is DatabaseOpenException or InvalidDataException or IOException or ArgumentException or UnauthorizedAccessException)
        {
            CopyPath = "";
            ErrorMessage = $"The plain copy could not be made: {ex.Message}";
            return false;
        }
    }

    private async Task CopyAsync(string text)
    {
        if (CopyToClipboard is not null && text.Length > 0)
        {
            await CopyToClipboard(text);
        }
    }

    private void CloseDatabase()
    {
        _copy.Delete();
        CopyPath = "";
        BackupPath = "";
        SavedPath = "";
        _key = null;
        OpenedPath = "";
        RecoveryCode = "";
        CodeRequested = false;
        Info = null;
    }

    private static LoadResult Load(string path)
    {
        try
        {
            var info = DatabaseMaintenance.Inspect(path);
            if (info.Format != DatabaseFileFormat.Encrypted)
            {
                return new LoadResult(info, null, null);
            }

            return Load(path, DatabaseMaintenance.FindKey(path, DatabaseKeyStoreFactory.Create()));
        }
        catch (DatabaseOpenException ex)
        {
            return new LoadResult(null, null, null, ex.Message);
        }
    }

    private static LoadResult Load(string path, DatabaseKeyLookup lookup)
    {
        if (lookup.Status != DatabaseKeyStatus.Found)
        {
            return new LoadResult(null, null, lookup);
        }

        try
        {
            return new LoadResult(DatabaseMaintenance.Inspect(path, lookup.Key), lookup.Key, lookup);
        }
        catch (DatabaseOpenException ex)
        {
            return new LoadResult(null, null, lookup, ex.Message);
        }
    }

    private void Apply(string path, LoadResult result)
    {
        ErrorMessage = "";
        Message = "";
        OpenedPath = path;
        CodeRequested = false;

        if (result.Failure is not null)
        {
            ErrorMessage = result.Failure;
            return;
        }

        switch (result.Lookup?.Status)
        {
            case DatabaseKeyStatus.KeyNeeded:
                CodeRequested = true;
                Message = "The key was not found on this computer. Enter the recovery code of this database.";
                return;
            case DatabaseKeyStatus.WrongCode:
                CodeRequested = true;
                ErrorMessage = "The recovery code is wrong for this database.";
                return;
            case DatabaseKeyStatus.FileMissing:
                ErrorMessage = "The file does not exist.";
                return;
            case DatabaseKeyStatus.KeyFileMissing:
                ErrorMessage = "The database is encrypted but its key file (.key.json) is missing next to it, so it cannot be unlocked.";
                return;
            case DatabaseKeyStatus.KeyFileDamaged:
                ErrorMessage = "The key file (.key.json) next to the database is damaged or unreadable.";
                return;
        }

        var info = result.Info;
        if (info is null || info.Format == DatabaseFileFormat.Missing)
        {
            ErrorMessage = "The file does not exist or is empty.";
            return;
        }

        _key = result.Key;
        Info = info;
        if (info.SchemaVersion is null)
        {
            ErrorMessage = DescribeProblem(info.Problem);
        }
        else if (info.SchemaVersion > SqliteDatabase.LatestSchemaVersion)
        {
            ErrorMessage = $"This database is v{info.SchemaVersion}, newer than the v{SqliteDatabase.LatestSchemaVersion} this tool supports. It cannot be changed.";
        }
    }

    private static string DescribeProblem(DatabaseProblem? problem) => problem switch
    {
        DatabaseProblem.Damaged => "The file is damaged or is not a WowStopwatcher database.",
        DatabaseProblem.KeyRejected => "The key does not open this database.",
        DatabaseProblem.KeyRequired => "The database is encrypted and needs a key.",
        DatabaseProblem.KeyFileDamaged => "The key file (.key.json) next to the database is damaged.",
        DatabaseProblem.Unavailable => "The file could not be opened (in use or no access).",
        DatabaseProblem.NewerVersion => "The database was written by a newer app version.",
        _ => "The database could not be read.",
    };

    public void Dispose() => _copy.Delete();

    private sealed record LoadResult(DatabaseFileInfo? Info, DatabaseKey? Key, DatabaseKeyLookup? Lookup, string? Failure = null);
}
