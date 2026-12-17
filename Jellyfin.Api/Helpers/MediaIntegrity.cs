using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Api.Helpers;

/// <summary>One read-only background job per server. No user-provided paths or command arguments.</summary>
internal static class MediaIntegrity
{
    private static readonly object Gate = new();
    private static readonly List<Finding> Copies = [];
    private static readonly Dictionary<Guid, Finding> Failures = [];
    private static CancellationTokenSource? _stop;
    private static string _state = "idle";
    private static string _mode = string.Empty;
    private static string _current = string.Empty;
    private static int _total;
    private static int _checked;
    private static int _skipped;

    internal static object Status()
    {
        lock (Gate)
        {
            return new
            {
                State = _state, Mode = _mode, Current = _current, Total = _total, Checked = _checked, Skipped = _skipped,
                Issues = Copies.Concat(Failures.Values).ToArray()
            };
        }
    }

    internal static void Stop()
    {
        lock (Gate)
        {
            _stop?.Cancel();
        }
    }

    internal static bool Start(List<Target> files, string mode, string encoder, CancellationToken shutdown)
    {
        lock (Gate)
        {
            if (_stop is not null)
            {
                return false;
            }

            var source = CancellationTokenSource.CreateLinkedTokenSource(shutdown);
            _stop = source;
            _mode = mode;
            _state = "running";
            _total = files.Count;
            _checked = _skipped = 0;
            if (mode == "duplicates")
            {
                Copies.Clear();
            }

            _ = Task.Run(() => RunAsync(files, mode, encoder, source), CancellationToken.None);
            return true;
        }
    }

    private static async Task RunAsync(List<Target> files, string mode, string encoder, CancellationTokenSource source)
    {
        var state = "complete";
        var token = source.Token;
        try
        {
            var sizes = new Dictionary<long, List<Target>>();
            foreach (var file in files)
            {
                token.ThrowIfCancellationRequested();
                lock (Gate)
                {
                    _current = file.Name;
                }

                try
                {
                    if (!Path.IsPathFullyQualified(file.Path) || !File.Exists(file.Path)
                        || Path.GetExtension(file.Path).Equals(".strm", StringComparison.OrdinalIgnoreCase))
                    {
                        throw new IOException();
                    }

                    if (mode == "duplicates")
                    {
                        var length = new FileInfo(file.Path).Length;
                        if (!sizes.TryGetValue(length, out var group))
                        {
                            group = [];
                            sizes.Add(length, group);
                        }

                        group.Add(file);
                    }
                    else
                    {
                        var ok = await DecodeAsync(encoder, file.Path, token).ConfigureAwait(false);
                        lock (Gate)
                        {
                            if (ok)
                            {
                                Failures.Remove(file.Id);
                            }
                            else
                            {
                                Failures[file.Id] = new Finding("decode", file.Name, file.Id.ToString("N"));
                            }
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException)
                {
                    lock (Gate)
                    {
                        _skipped++;
                    }
                }

                lock (Gate)
                {
                    _checked++;
                }
            }

            if (mode == "duplicates")
            {
                await CompareAsync(sizes.Values.Where(g => g.Count > 1).ToList(), token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            state = "cancelled";
        }
        catch (Exception ex)
        {
            state = "failed";
            Trace.TraceError("Media check failed: {0}", ex.GetType().Name);
        }
        finally
        {
            lock (Gate)
            {
                _state = state;
                _current = string.Empty;
                _stop = null;
                source.Dispose();
            }
        }
    }

    private static async Task CompareAsync(List<List<Target>> groups, CancellationToken token)
    {
        lock (Gate)
        {
            _mode = "hash";
            _total = groups.Sum(g => g.Count);
            _checked = 0;
        }

        var buffer = new byte[65536];
        foreach (var group in groups)
        {
            var prefixes = new Dictionary<string, List<Target>>(StringComparer.Ordinal);
            foreach (var file in group)
            {
                token.ThrowIfCancellationRequested();
                lock (Gate)
                {
                    _current = file.Name;
                }

                try
                {
                    await using var stream = File.OpenRead(file.Path);
                    var length = await stream.ReadAtLeastAsync(buffer, buffer.Length, false, token).ConfigureAwait(false);
                    var key = Convert.ToHexString(SHA256.HashData(buffer.AsSpan(0, length)));
                    if (!prefixes.TryGetValue(key, out var matches))
                    {
                        matches = [];
                        prefixes.Add(key, matches);
                    }

                    matches.Add(file);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    lock (Gate)
                    {
                        _skipped++;
                    }
                }

                lock (Gate)
                {
                    _checked++;
                }
            }

            foreach (var matches in prefixes.Values.Where(g => g.Count > 1))
            {
                var hashes = new Dictionary<string, Target>(StringComparer.Ordinal);
                foreach (var file in matches)
                {
                    token.ThrowIfCancellationRequested();
                    lock (Gate)
                    {
                        _current = file.Name;
                    }

                    try
                    {
                        await using var stream = File.OpenRead(file.Path);
                        var digest = Convert.ToHexString(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false));
                        if (hashes.TryGetValue(digest, out var first))
                        {
                            lock (Gate)
                            {
                                Copies.Add(new Finding("duplicate", file.Name + " = " + first.Name, file.Id.ToString("N")));
                            }
                        }
                        else
                        {
                            hashes.Add(digest, file);
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        lock (Gate)
                        {
                            _skipped++;
                        }
                    }
                }
            }
        }
    }

    private static async Task<bool> DecodeAsync(string encoder, string path, CancellationToken token)
    {
        var start = new ProcessStartInfo(encoder)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            ArgumentList =
            {
                "-nostdin", "-v", "quiet", "-xerror", "-protocol_whitelist", "file",
                "-threads", "2", "-i", path, "-map", "0:V:0", "-map", "0:a", "-f", "null", "-"
            }
        };
        using var process = Process.Start(start) ?? throw new IOException();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromHours(6));
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            return process.ExitCode == 0;
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                process.Kill(true);
            }

            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            throw new TimeoutException();
        }
    }

    internal sealed record Target(Guid Id, string Path, string Name);

    internal sealed record Finding(string Kind, string Name, string Id);
}
