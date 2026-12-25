namespace DriveExtractor;

internal static class UpdatePreferences
{
    private static readonly string SettingsFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "GoogleDriveExtractor", "automatic-updates.txt");

    public static bool Automatic
    {
        get
        {
            try { return bool.TryParse(File.ReadAllText(SettingsFile), out var enabled) && enabled; }
            catch (FileNotFoundException) { return true; }
            catch (DirectoryNotFoundException) { return true; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }
        set
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile)!);
            string temp = SettingsFile + "." + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(temp, value.ToString());
                File.Move(temp, SettingsFile, overwrite: true);
            }
            finally { File.Delete(temp); }
        }
    }
}
