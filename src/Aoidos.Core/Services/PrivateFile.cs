namespace Aoidos.Core.Services;

/// <summary>Writes files with account data. On Linux and Mac only the current user can read them; Windows encrypts them instead.</summary>
public static class PrivateFile
{
    public static void Write(string path, byte[] content)
    {
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            const UnixFileMode ownerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            options.UnixCreateMode = ownerOnly;
            if (File.Exists(path)) // the mode above only applies to new files
                File.SetUnixFileMode(path, ownerOnly);
        }

        using var file = new FileStream(path, options);
        file.Write(content);
    }
}
