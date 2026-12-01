namespace WowStopwatcher.App.Features.Invoicing;

/// <summary>Picks a file name that does not exist yet by adding " (2)", " (3)"… before the extension.</summary>
public static class UniqueFileName
{
    /// <summary>
    /// Returns <paramref name="fileName"/> when <paramref name="exists"/> says it is free, otherwise the first free "name (n).ext" with n from 2.
    /// </summary>
    public static string Next(string fileName, Func<string, bool> exists)
    {
        if (!exists(fileName))
        {
            return fileName;
        }

        var name = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);
        for (var n = 2; ; n++)
        {
            var candidate = $"{name} ({n}){extension}";
            if (!exists(candidate))
            {
                return candidate;
            }
        }
    }
}
