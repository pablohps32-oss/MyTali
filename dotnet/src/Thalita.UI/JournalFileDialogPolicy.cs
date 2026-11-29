using System;
using System.Collections.Generic;
using System.IO;
using System.Security;

namespace Thalita.UI;

/// <summary>Chooses a readable starting folder for the optional manual journal verifier.</summary>
public static class JournalFileDialogPolicy
{
    public static string ResolveInitialDirectory(params string?[] candidates)
    {
        foreach (string? candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate)) continue;

            try
            {
                string fullPath = Path.GetFullPath(candidate);
                if (!Directory.Exists(fullPath)) continue;

                using IEnumerator<string> entries = Directory.EnumerateFileSystemEntries(fullPath).GetEnumerator();
                _ = entries.MoveNext();
                return fullPath;
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or
                                       NotSupportedException or SecurityException)
            {
                // Protected or unavailable folders should not prevent the file picker from opening.
            }
        }

        return AppContext.BaseDirectory;
    }
}
