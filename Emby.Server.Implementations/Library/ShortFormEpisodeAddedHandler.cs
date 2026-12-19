#nullable enable

using System;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaSegments;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Netfluis;

/// <summary>
/// Gives a short-form episode its ending segment as soon as it enters the library, instead of
/// waiting up to 12 h for the media segment scan, so a new episode skips its ending on the first play.
/// </summary>
public sealed class ShortFormEpisodeAddedHandler : IHostedService, IDisposable
{
    // A first scan adds hundreds of episodes at once: probe two at a time.
    private readonly SemaphoreSlim _probes = new(2);
    private readonly ILibraryManager _libraryManager;
    private readonly IMediaSegmentManager _mediaSegmentManager;
    private readonly ILogger<ShortFormEpisodeAddedHandler> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="ShortFormEpisodeAddedHandler"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="mediaSegmentManager">The media segment manager.</param>
    /// <param name="logger">The logger.</param>
    public ShortFormEpisodeAddedHandler(ILibraryManager libraryManager, IMediaSegmentManager mediaSegmentManager, ILogger<ShortFormEpisodeAddedHandler> logger)
    {
        _libraryManager = libraryManager;
        _mediaSegmentManager = mediaSegmentManager;
        _logger = logger;
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _libraryManager.ItemAdded += OnItemAdded;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        _libraryManager.ItemAdded -= OnItemAdded;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public void Dispose() => _probes.Dispose();

    private void OnItemAdded(object? sender, ItemChangeEventArgs e)
    {
        var item = e.Item;
        if (!item.IsFileProtocol || !ShortFormSeries.IsShortFormEpisode(item))
        {
            return;
        }

        // Off the scan thread: the provider runs ffprobe on the file.
        _ = Task.Run(async () =>
        {
            try
            {
                await _probes.WaitAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            try
            {
                var libraryOptions = _libraryManager.GetLibraryOptions(item);
                await _mediaSegmentManager.RunSegmentPluginProviders(item, libraryOptions, false, CancellationToken.None).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // A failure here only delays the segment to the next scheduled scan.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                _logger.LogError(ex, "Could not create the ending segment of new episode {Path}", item.Path);
            }
            finally
            {
                _probes.Release();
            }
        });
    }
}
