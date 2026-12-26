using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Xenon.Core.Patching;

public enum PatcherStatus
{
    NotPatched,
    Installed,
    NeedsCleanup,
    ForeignBepInEx
}

public sealed class PatcherFileRecord
{
    /// <summary>"file" or "directory".</summary>
    public string Type { get; set; } = "file";
    /// <summary>"created", "replaced" or "directory".</summary>
    public string Action { get; set; } = "created";
    public string RelativePath { get; set; } = string.Empty;
    public string? BackupPath { get; set; }
    public string? OriginalSha256 { get; set; }
    public string? InstalledSha256 { get; set; }
}

public sealed class PatcherManifest
{
    public int SchemaVersion { get; set; } = 1;
    public string GameDirectory { get; set; } = string.Empty;
    public string GameVersion { get; set; } = string.Empty;
    public string UnityVersion { get; set; } = string.Empty;
    public string BepInExVersion { get; set; } = string.Empty;
    public string BepInExSha256 { get; set; } = string.Empty;
    public string LoaderVersion { get; set; } = "1.0.0";
    public DateTime InstalledUtc { get; set; } = DateTime.UtcNow;
    public bool Complete { get; set; }
    public List<PatcherFileRecord> Files { get; set; } = new();
}

public sealed class PatcherResult
{
    public bool Success { get; set; }
    public string Message { get; set; } = string.Empty;
    public PatcherStatus Status { get; set; }
    public string? LogPath { get; set; }
    public int FilesAdded { get; set; }
    public int FilesReplaced { get; set; }
    public int FilesRestored { get; set; }
    public int FilesRemoved { get; set; }
    public List<string> Leftovers { get; set; } = new();
}

/// <summary>Writes timestamped lines to a log file and an optional UI sink.</summary>
public sealed class PatcherLogger
{
    private readonly object _gate = new();
    private readonly Action<string>? _sink;

    public string LogPath { get; }
    public List<string> Lines { get; } = new();

    public PatcherLogger(string logDirectory, Action<string>? sink = null)
    {
        _sink = sink;
        Directory.CreateDirectory(logDirectory);
        LogPath = Path.Combine(logDirectory, "patcher-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".log");
        var header = "XenonPatcher log " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + Environment.NewLine;
        File.AppendAllText(LogPath, header, new UTF8Encoding(false));
    }

    public void Line(string message)
    {
        var line = "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + message;
        lock (_gate)
        {
            Lines.Add(line);
            try { File.AppendAllText(LogPath, line + Environment.NewLine, new UTF8Encoding(false)); } catch { /* logging must never break the operation */ }
        }
        _sink?.Invoke(line);
    }

    public void Blank() => Line(string.Empty);
}

public static class PatcherConstants
{
    public const string StateFolderName = "XenonPatcher";
    public const string BepInExVersion = "5.4.23.6";
    public const string BepInExDownloadUrl = "https://github.com/BepInEx/BepInEx/releases/download/v5.4.23.6/BepInEx_win_x64_5.4.23.6.zip";
    public const string BepInExSha256 = "6c57a714a892efb4e9e1fef63d608a3391f30ec984031c465404e4ee381a0755";
    public const string PayloadFolderName = "Xenon";
    public const string LoaderFileName = "Xenon.Loader.dll";
    public const string CoreFileName = "Xenon.Core.dll";
    public const string LoaderVersion = "1.0.0";
    public const string BepInExArchiveName = "BepInEx_win_x64_" + BepInExVersion + ".zip";
}
