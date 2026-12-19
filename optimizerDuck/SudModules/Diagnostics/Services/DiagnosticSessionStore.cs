using System.IO;
using System.Text;
using System.Text.Json;
using optimizerDuck.Common.Helpers;
using optimizerDuck.SudModules.Diagnostics.Models;

namespace optimizerDuck.SudModules.Diagnostics.Services;

/// <summary>
///     Atomically persists Before/After diagnostic snapshots so the initial baseline remains intact
///     across rescans until a new maintenance session is explicitly started.
/// </summary>
public static class DiagnosticSessionStore
{
    private static readonly Lock _storeLock = new();
    private static readonly JsonSerializerOptions _jsonOptions = new() { WriteIndented = true };

    /// <summary>Default path for the persisted active diagnostic session.</summary>
    public static string DefaultSessionPath =>
        Path.Combine(Shared.RootDirectory, "Sessions", "current-session.json");

    /// <summary>
    ///     Loads the persisted diagnostic session, returning <see langword="null"/> when missing,
    ///     corrupt, or temporarily inaccessible.
    /// </summary>
    public static DiagnosticSession? Load(string? path = null)
    {
        var resolvedPath = ResolvePath(path);
        lock (_storeLock)
        {
            return LoadUnsafe(resolvedPath).Session;
        }
    }

    /// <summary>
    ///     Records a scan snapshot into the active session. The first snapshot initializes
    ///     <see cref="DiagnosticSession.Before"/>; subsequent snapshots preserve Before and update
    ///     <see cref="DiagnosticSession.After"/>. When an existing file cannot be read, returns an
    ///     in-memory session without overwriting disk.
    /// </summary>
    public static DiagnosticSession RecordSnapshot(
        DiagnosticSnapshot snapshot,
        string? path = null
    )
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var resolvedPath = ResolvePath(path);

        lock (_storeLock)
        {
            var loadResult = LoadUnsafe(resolvedPath);
            if (loadResult.Status == SessionLoadStatus.Unreadable)
                return CreateNewSession(snapshot);

            var updated =
                loadResult.Status == SessionLoadStatus.Loaded && loadResult.Session is { } existing
                    ? existing with { After = snapshot }
                    : CreateNewSession(snapshot);

            TryWriteUnsafe(resolvedPath, updated);
            return updated;
        }
    }

    /// <summary>
    ///     Starts a brand-new diagnostic session using <paramref name="initialSnapshot"/> as the
    ///     new baseline and clearing any previous After snapshot.
    /// </summary>
    public static DiagnosticSession StartNewSession(
        DiagnosticSnapshot initialSnapshot,
        string? path = null
    )
    {
        ArgumentNullException.ThrowIfNull(initialSnapshot);
        var resolvedPath = ResolvePath(path);

        lock (_storeLock)
        {
            var session = CreateNewSession(initialSnapshot);
            TryWriteUnsafe(resolvedPath, session);
            return session;
        }
    }

    /// <summary>
    ///     Deletes the persisted session file if present without throwing on lock or I/O errors.
    /// </summary>
    public static void ClearSession(string? path = null)
    {
        var resolvedPath = ResolvePath(path);
        lock (_storeLock)
        {
            try
            {
                if (File.Exists(resolvedPath))
                    File.Delete(resolvedPath);
            }
            catch (Exception ex)
                when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // Locked or inaccessible session files must never crash the app.
            }
        }
    }

    private static string ResolvePath(string? path) =>
        string.IsNullOrWhiteSpace(path) ? DefaultSessionPath : path;

    private static DiagnosticSession CreateNewSession(DiagnosticSnapshot initialSnapshot) =>
        new(
            SessionId: Guid.NewGuid().ToString("N"),
            StartedAtUtc: initialSnapshot.CapturedAtUtc,
            Before: initialSnapshot,
            After: null
        );

    private static SessionLoadResult LoadUnsafe(string path)
    {
        try
        {
            if (!File.Exists(path))
                return new SessionLoadResult(SessionLoadStatus.Missing, null);

            var json = File.ReadAllText(path, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(json))
                return new SessionLoadResult(SessionLoadStatus.Corrupt, null);

            var session = JsonSerializer.Deserialize<DiagnosticSession>(json, _jsonOptions);
            return session is not null && session.Before is not null
                ? new SessionLoadResult(SessionLoadStatus.Loaded, session)
                : new SessionLoadResult(SessionLoadStatus.Corrupt, null);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new SessionLoadResult(SessionLoadStatus.Missing, null);
        }
        catch (JsonException)
        {
            return new SessionLoadResult(SessionLoadStatus.Corrupt, null);
        }
        catch (Exception ex)
            when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return new SessionLoadResult(SessionLoadStatus.Unreadable, null);
        }
    }

    private enum SessionLoadStatus
    {
        Missing,
        Loaded,
        Corrupt,
        Unreadable,
    }

    private readonly record struct SessionLoadResult(
        SessionLoadStatus Status,
        DiagnosticSession? Session
    );

    private static void TryWriteUnsafe(string path, DiagnosticSession session)
    {
        string? tempPath = null;
        try
        {
            var fullPath = Path.GetFullPath(path);
            var directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrWhiteSpace(directory))
                Directory.CreateDirectory(directory);

            tempPath = $"{fullPath}.{Guid.NewGuid():N}.tmp";
            var json = JsonSerializer.Serialize(session, _jsonOptions);
            File.WriteAllText(
                tempPath,
                json,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)
            );
            File.Move(tempPath, fullPath, overwrite: true);
        }
        catch (Exception ex)
            when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // A locked or read-only session file must never crash the app.
        }
        finally
        {
            if (tempPath is not null)
            {
                try
                {
                    if (File.Exists(tempPath))
                        File.Delete(tempPath);
                }
                catch
                {
                    // Best-effort temp cleanup.
                }
            }
        }
    }
}
