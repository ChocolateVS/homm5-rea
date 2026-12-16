using Godot;
using H5.Save;

namespace H5Reborn.Save;

/// <summary>Save files in a Godot user:// folder (desktop: %APPDATA%\Godot\app_userdata\H5Reborn; browser: IndexedDB).</summary>
public sealed class GodotSaveStorage(string dir) : ISaveStorage
{
    public string Dir { get; } = dir;

    public IEnumerable<string> List()
    {
        using var d = DirAccess.Open(Dir);
        if (d == null) return Array.Empty<string>();
        var files = d.GetFiles();
        // Temporary files of Write left by a save that never finished (a crash, a closed tab): removed once they are
        // older than DirectorySaveStorage.StaleTemporary, so one that is being written right now stays.
        double before = Time.GetUnixTimeFromSystem() - DirectorySaveStorage.StaleTemporary.TotalSeconds;
        foreach (var tmp in files.Where(f => f.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)))
            if (Godot.FileAccess.GetModifiedTime($"{Dir}/{tmp}") is var t && t > 0 && t < before) d.Remove(tmp);
        return files.Where(f => f.EndsWith(".sav", StringComparison.OrdinalIgnoreCase)).ToList();
    }

    public bool Exists(string fileName) => Godot.FileAccess.FileExists($"{Dir}/{fileName}");

    public byte[] Read(string fileName) =>
        Godot.FileAccess.GetFileAsBytes($"{Dir}/{fileName}") is { Length: > 0 } b ? b
            : throw new IOException($"cannot read {fileName}: {Godot.FileAccess.GetOpenError()}");

    public void Write(string fileName, byte[] data)
    {
        DirAccess.MakeDirRecursiveAbsolute(Dir);
        // Write-then-rename so an interrupted save never replaces a good one. The temporary file is this call's own
        // (as DirectorySaveStorage.Write): two writers of one name never write into each other's.
        var tmpName = $"{fileName}.{Guid.NewGuid():N}.tmp";
        using (var f = Godot.FileAccess.Open($"{Dir}/{tmpName}", Godot.FileAccess.ModeFlags.Write)
                       ?? throw new IOException($"cannot write {fileName}: {Godot.FileAccess.GetOpenError()}"))
            f.StoreBuffer(data);
        using var d = DirAccess.Open(Dir) ?? throw new IOException($"cannot open {Dir}: {DirAccess.GetOpenError()}");
        // Only DirAccess, so the browser's user:// (IndexedDB) takes the same path. A rename that replaces the save in
        // one step is tried first; where the platform refuses an existing target, the old save is removed and the
        // rename done again. Another writer or a reader may hold the save for a moment: that is waited out (not in
        // the browser, which has one thread and so nobody else to wait for).
        // The browser: Emscripten's rename over an existing file leaves the replaced file's node (and its whole contents)
        // in the file system's name table for good — every current.replay written at an end of turn stayed in the page's
        // memory (300 MB in 5 min of autoplay). Remove the old file first there (one thread: nothing reads in between).
        if (OperatingSystem.IsBrowser() && d.FileExists(fileName)) d.Remove(fileName);
        var err = Error.Failed;
        for (int attempt = 0, tries = OperatingSystem.IsBrowser() ? 1 : 200; attempt < tries; attempt++)
        {
            err = d.Rename(tmpName, fileName);
            if (err != Error.Ok && d.FileExists(fileName) && d.Remove(fileName) == Error.Ok) err = d.Rename(tmpName, fileName);
            if (err == Error.Ok) return;
            if (attempt + 1 < tries) Thread.Sleep(5);
        }
        d.Remove(tmpName);
        throw new IOException($"cannot write {fileName}: {err}");
    }

    public void Delete(string fileName)
    {
        using var d = DirAccess.Open(Dir);
        d?.Remove(fileName);
    }
}
