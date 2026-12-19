#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.MediaSegments;
using MediaBrowser.Model;
using MediaBrowser.Model.MediaSegments;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Netfluis;

/// <summary>
/// Marks the ending of short-form episodes (<see cref="ShortFormSeries"/>) as an <c>Outro</c>
/// segment: the last 31 s of the audio track. The audio track is measured with ffprobe because the
/// container duration can run past it (12 Chiikawa files carry subtitles up to 13 s longer).
/// </summary>
public sealed class FixedEndingSegmentProvider : IMediaSegmentProvider
{
    private static readonly TimeSpan _probeTimeout = TimeSpan.FromSeconds(30);

    private readonly ILibraryManager _libraryManager;
    private readonly IMediaEncoder _mediaEncoder;
    private readonly ILogger<FixedEndingSegmentProvider> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="FixedEndingSegmentProvider"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="mediaEncoder">The media encoder, for the ffprobe path.</param>
    /// <param name="logger">The logger.</param>
    public FixedEndingSegmentProvider(ILibraryManager libraryManager, IMediaEncoder mediaEncoder, ILogger<FixedEndingSegmentProvider> logger)
    {
        _libraryManager = libraryManager;
        _mediaEncoder = mediaEncoder;
        _logger = logger;
    }

    /// <inheritdoc />
    public string Name => "Netfluis · Ending fijo";

    /// <inheritdoc />
    public ValueTask<bool> Supports(BaseItem item) => ValueTask.FromResult(ShortFormSeries.IsShortFormEpisode(item));

    /// <inheritdoc />
    public async Task<IReadOnlyList<MediaSegmentDto>> GetMediaSegments(MediaSegmentGenerationRequest request, CancellationToken cancellationToken)
    {
        var item = _libraryManager.GetItemById(request.ItemId);
        if (item is null || !item.IsFileProtocol || !File.Exists(item.Path))
        {
            // Nothing to measure: keep whatever an earlier scan stored.
            return request.ExistingSegments;
        }

        // Measured on every pass, so a replaced file gets its segment corrected.
        var audioLength = await ProbeAudioLengthAsync(item.Path, cancellationToken).ConfigureAwait(false);
        if (audioLength is null)
        {
            // A failed probe must not replace a measured ending with one from the container length,
            // which runs long on files with longer subtitles. Only a never-measured episode uses it.
            if (request.ExistingSegments.Count > 0)
            {
                return request.ExistingSegments;
            }

            if (item.RunTimeTicks is long runTimeTicks)
            {
                audioLength = TimeSpan.FromTicks(runTimeTicks);
            }
        }

        var ending = audioLength is null ? null : ShortFormSeries.EndingFor(audioLength.Value);
        if (ending is null)
        {
            _logger.LogWarning(
                "No fixed ending for {Path}: audio length {Length} is outside {Min}-{Max}; it plays whole",
                item.Path,
                audioLength,
                ShortFormSeries.MinAudioLength,
                ShortFormSeries.MaxAudioLength);
            return [];
        }

        return
        [
            new MediaSegmentDto
            {
                ItemId = item.Id,
                Type = MediaSegmentType.Outro,
                StartTicks = ending.Value.Start,
                EndTicks = ending.Value.End
            }
        ];
    }

    /// <inheritdoc />
    public Task CleanupExtractedData(Guid itemId, CancellationToken cancellationToken) => Task.CompletedTask;

    private async Task<TimeSpan?> ProbeAudioLengthAsync(string path, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_probeTimeout);

        var startInfo = new ProcessStartInfo
        {
            FileName = _mediaEncoder.ProbePath,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in new[] { "-v", "error", "-select_streams", "a:0", "-show_entries", "stream=duration:stream_tags=DURATION", "-of", "default=noprint_wrappers=1", path })
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = startInfo };
        try
        {
            process.Start();
            // A read blocked on a stalled file does not see the token: end the process instead.
            using var registration = timeout.Token.Register(() => TryKill(process));
            var output = await process.StandardOutput.ReadToEndAsync(timeout.Token).ConfigureAwait(false);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            return ShortFormSeries.ParseAudioLength(output);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("ffprobe timed out reading the audio length of {Path}", path);
            TryKill(process);
            return null;
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            _logger.LogWarning(ex, "ffprobe could not read the audio length of {Path}", path);
            return null;
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(true);
            }
        }
        catch (InvalidOperationException)
        {
            // Already gone.
        }
    }
}
