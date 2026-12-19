#nullable enable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace VL.Core;

internal static class AppWorkingDirectory
{
    private static readonly ConcurrentDictionary<string, string> InstanceDirectories = new(StringComparer.OrdinalIgnoreCase);
    private static readonly List<InstanceDirectory> HeldInstanceDirectories = new();

    /// <summary>
    /// Gets an application-specific working directory for storing data.
    /// </summary>
    /// <param name="appVersionOverride">An optional version segment used instead of the entry assembly version.</param>
    /// <param name="usePerInstanceDirectory">
    /// If <see langword="true"/>, reserves and returns a per-process subdirectory so concurrently running instances do not write into the same folder.
    /// </param>
    /// <returns>
    /// The resolved path, or <see langword="null"/> when no suitable base path can be determined.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="appVersionOverride"/> is <see langword="null"/>.</exception>
    public static string? GetWorkingDirectoryForApp(string? appVersionOverride = null, bool usePerInstanceDirectory = false)
    {
        var sharedDirectory = GetSharedWorkingDirectoryForApp(appVersionOverride);
        if (sharedDirectory is null || !usePerInstanceDirectory)
            return sharedDirectory;

        return InstanceDirectories.GetOrAdd(sharedDirectory, static sharedDirectory =>
        {
            var processPath = Environment.ProcessPath ?? Assembly.GetEntryAssembly()?.Location ?? AppContext.BaseDirectory;
            var instanceDirectory = InstanceDirectory.Allocate(sharedDirectory, processPath);
            // Held for the lifetime of the process
            lock (HeldInstanceDirectories)
                HeldInstanceDirectories.Add(instanceDirectory);
            return instanceDirectory.Path;
        });
    }

    internal static string GetWorkingDirectoryForVVVVOrApp(string? vvvvVersion)
    {
        var appName = Assembly.GetEntryAssembly()?.GetName().Name;
        var appVersionOverride = appName == "vvvv" || appName == "vvvvc" ? vvvvVersion : null;
        return GetWorkingDirectoryForApp(appVersionOverride, usePerInstanceDirectory: true) ?? Path.Combine(Path.GetTempPath(), appName!);
    }

    private static string? GetSharedWorkingDirectoryForApp(string? appVersionOverride)
    {
        // Check if we have write access to the base directory of the app
        // If yes, use it as it supports the portable case
        // If no, setup a directory in the user profile
        var appBasePath = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (FileSystemUtils.HasWriteAccess(appBasePath))
            return appBasePath;

        var localAppDataPath = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppDataPath))
            return null;

        var entryAssembly = Assembly.GetEntryAssembly();
        if (entryAssembly is null)
            return null;

        var appName = entryAssembly.GetName().Name;
        var appVersion = appVersionOverride ?? entryAssembly.GetName().Version?.ToString();

        if (appName != null && appVersion != null)
            return Path.Combine(localAppDataPath, appName, appVersion);
        if (appName != null)
            return Path.Combine(localAppDataPath, appName);

        return null;
    }
}

/// <summary>
/// The working directory a process holds: the first process of an executable takes the shared directory itself, each further one
/// running at the same time a folder <c>instance-NNNN</c> in it.
/// </summary>
/// <remarks>
/// The hold is a lock file in the directory, open without sharing and deleted when it closes, so that it ends with the process.
/// A file is seen by every process that writes into the directory, also by one in another AppContainer, where a named mutex is not:
/// each container has a namespace of its own for named objects.
/// The name of the file carries the path of the executable, so that different executables (vvvv and vvvvc) share the directory.
/// </remarks>
internal sealed class InstanceDirectory : IDisposable
{
    private const int ERROR_SHARING_VIOLATION = 32;
    private const int ERROR_LOCK_VIOLATION = 33;

    private readonly FileStream lockFile;

    private InstanceDirectory(string path, FileStream lockFile)
    {
        Path = path;
        this.lockFile = lockFile;
    }

    public string Path { get; }

    public static InstanceDirectory Allocate(string sharedDirectory, string processPath)
    {
        var lockFileName = GetLockFileName(processPath);
        for (var slot = -1; ; slot++)
        {
            var directory = slot < 0 ? sharedDirectory : System.IO.Path.Combine(sharedDirectory, $"instance-{slot:D4}");
            Directory.CreateDirectory(directory);
            var lockFile = TryLock(System.IO.Path.Combine(directory, lockFileName));
            if (lockFile != null)
                return new InstanceDirectory(directory, lockFile);
        }
    }

    public void Dispose() => lockFile.Dispose();

    private static FileStream? TryLock(string lockFilePath)
    {
        try
        {
            return new FileStream(lockFilePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, bufferSize: 1, FileOptions.DeleteOnClose);
        }
        catch (IOException e) when ((e.HResult & 0xFFFF) is ERROR_SHARING_VIOLATION or ERROR_LOCK_VIOLATION)
        {
            // Held by another process
            return null;
        }
        catch (UnauthorizedAccessException) when (File.Exists(lockFilePath))
        {
            // Released by another process but not deleted yet
            return null;
        }
    }

    private static string GetLockFileName(string processPath)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(processPath)));
        return $".vl-instance-{hash[..16]}.lock";
    }
}
