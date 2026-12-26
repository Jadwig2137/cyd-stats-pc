namespace CydStats;

// Settings of other programs are only changed in plain files. A link could lead the change somewhere else.
static class LinkedPath
{
    // Checks the path and its folders up to and including the root. Missing ones are fine.
    public static void Refuse(string root, string path, string message)
    {
        for (string? item = path; item is not null; item = Path.GetDirectoryName(item))
        {
            try
            {
                if (File.GetAttributes(item).HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException(message);
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            if (item == root) break;
        }
    }
}
