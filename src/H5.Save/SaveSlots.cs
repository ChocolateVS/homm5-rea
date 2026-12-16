namespace H5.Save;

/// <summary>Where save files live: a directory on disk, or Godot's user:// (desktop and browser).</summary>
public interface ISaveStorage
{
    IEnumerable<string> List();
    bool Exists(string fileName);
    byte[] Read(string fileName);
    void Write(string fileName, byte[] data);
    void Delete(string fileName);
}

public sealed class DirectorySaveStorage(string directory) : ISaveStorage
{
    public string Directory { get; } = directory;

    /// <summary>A temporary file of <see cref="Write"/> this old was left by a write that never finished (a crash, a kill).</summary>
    public static readonly TimeSpan StaleTemporary = TimeSpan.FromMinutes(1);

    public IEnumerable<string> List()
    {
        if (!System.IO.Directory.Exists(Directory)) return Enumerable.Empty<string>();
        RemoveStaleTemporaries();
        return System.IO.Directory.EnumerateFiles(Directory, "*.sav").Select(Path.GetFileName).OfType<string>();
    }

    /// <summary>Leftover temporary files are removed when the saves are listed; one that is still being written is too young.</summary>
    void RemoveStaleTemporaries()
    {
        try
        {
            var before = DateTime.UtcNow - StaleTemporary;
            foreach (var tmp in System.IO.Directory.EnumerateFiles(Directory, "*.tmp"))
                try { if (File.GetLastWriteTimeUtc(tmp) < before) File.Delete(tmp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public bool Exists(string fileName) => File.Exists(Path.Combine(Directory, fileName));
    public byte[] Read(string fileName) => File.ReadAllBytes(Path.Combine(Directory, fileName));

    public void Write(string fileName, byte[] data)
    {
        System.IO.Directory.CreateDirectory(Directory);
        // Write-then-rename so a crash never leaves a half-written save over a good one. The temporary file is this
        // call's own: two writers of one name (a host's server thread and its main thread, two games on one profile)
        // do not write into each other's, and the save is always one of them, whole.
        var path = Path.Combine(Directory, fileName);
        var tmp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(tmp, data);
            // The browser (Emscripten): a rename over an existing file keeps the replaced file's node and contents in
            // memory for good; remove it first there (one thread).
            if (OperatingSystem.IsBrowser() && File.Exists(path)) File.Delete(path);
            // Windows refuses the rename while another writer's rename or a reader holds the target: that passes at once.
            for (int attempt = 0; ; attempt++)
            {
                try { File.Move(tmp, path, overwrite: true); break; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < 200) { Thread.Sleep(5); }
            }
        }
        catch
        {
            try { File.Delete(tmp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    public void Delete(string fileName) => File.Delete(Path.Combine(Directory, fileName));
}

/// <summary>One entry of the saves list.</summary>
public sealed record SaveEntry(string FileName, SaveHeader Header);

/// <summary>
/// Save file naming and listing, following H5_Game.exe: files are "save_N.sav" with N
/// the first unused number counting from 0 (FUN_007ea770 probes save_%d.sav from 0 up);
/// the player-visible name is stored inside. Quicksave/quickload use the save whose name
/// is UI/Common/defaultsavename.txt ("quick", FUN_007e7500); autosaves are named from
/// UI/Common/autosavename.txt ("Autosave &lt;value=id&gt;").
/// </summary>
public static class SaveSlots
{
    public const string FilePattern = "save_{0}.sav";

    public static string NextFileName(ISaveStorage storage)
    {
        for (int i = 0; ; i++)
        {
            var name = string.Format(FilePattern, i);
            if (!storage.Exists(name)) return name;
        }
    }

    /// <summary>All readable saves, newest first. Damaged files are listed with <paramref name="damaged"/>.</summary>
    public static List<SaveEntry> List(ISaveStorage storage, List<string>? damaged = null)
    {
        var result = new List<SaveEntry>();
        foreach (var file in storage.List())
        {
            try { result.Add(new SaveEntry(file, SaveArchive.ReadHeader(storage.Read(file)))); }
            catch (Exception e) when (e is SaveCorruptException or IOException or System.Text.Json.JsonException)
            {
                damaged?.Add(file);
            }
        }
        return result.OrderByDescending(e => e.Header.SavedUtc).ThenBy(e => e.FileName, StringComparer.Ordinal).ToList();
    }

    public static SaveEntry? FindByName(ISaveStorage storage, string name) =>
        List(storage).FirstOrDefault(e => string.Equals(e.Header.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Writes a save under its header name: an existing save with the same name is
    /// overwritten in place (the caller confirms first), otherwise a new save_N.sav is used.
    /// Returns the file name written.
    /// </summary>
    public static string Write(ISaveStorage storage, SaveArchive save)
    {
        var file = FindByName(storage, save.Header.Name)?.FileName ?? NextFileName(storage);
        storage.Write(file, save.ToBytes());
        return file;
    }

    /// <summary>
    /// Automatic save names (CSavesCreator vf 0x1c, H5_Game.exe 007f9e10): the template ("Autosave &lt;value=id&gt;",
    /// "Before Combat &lt;value=id&gt;") is formatted with ids 1..3; the first name without a save is used, else the
    /// oldest of the three saves is overwritten.
    /// </summary>
    public static string RotatingName(ISaveStorage storage, string template)
    {
        var saves = List(storage);
        string? oldest = null;
        var oldestTime = DateTime.MaxValue;
        for (int id = 1; id <= 3; id++)
        {
            var name = Format(template, id.ToString());
            var e = saves.FirstOrDefault(x => string.Equals(x.Header.Name, name, StringComparison.OrdinalIgnoreCase));
            if (e == null) return name;
            if (e.Header.SavedUtc < oldestTime) { oldestTime = e.Header.SavedUtc; oldest = name; }
        }
        return oldest!;
    }

    /// <summary>Formats an original text template such as "Autosave &lt;value=id&gt;".</summary>
    public static string Format(string template, string id) =>
        template.Replace("<value=id>", id, StringComparison.OrdinalIgnoreCase).Trim();
}
