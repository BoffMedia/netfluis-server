using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Api.Helpers;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Netfluis;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;

namespace Jellyfin.Api.Controllers;

/// <summary>Read-only discovery and media diagnostics.</summary>
[Authorize]
public class NetfluisController : BaseJellyfinApiController
{
    private readonly IUserManager _users;
    private readonly ILibraryManager _library;
    private readonly IDbContextFactory<JellyfinDbContext> _factory;

    /// <summary>Initializes a new instance of the <see cref="NetfluisController"/> class.</summary>
    /// <param name="users">User manager.</param>
    /// <param name="library">Library manager.</param>
    /// <param name="factory">Database factory.</param>
    public NetfluisController(IUserManager users, ILibraryManager library, IDbContextFactory<JellyfinDbContext> factory)
    {
        _users = users;
        _library = library;
        _factory = factory;
    }

    /// <summary>Gets ordered movie groups accessible to the current viewer.</summary>
    /// <returns>Collection names and movie identifiers.</returns>
    [HttpGet("Collections")]
    public IActionResult GetSmartCollections()
    {
        var user = _users.GetUserById(RequestHelpers.GetUserId(User, null));
        if (user is null)
        {
            return Forbid();
        }

        var movies = _library.GetItemList(new InternalItemsQuery(user)
        {
            Recursive = true,
            IncludeItemTypes = [BaseItemKind.Movie],
            IsVirtualItem = false
        }).OfType<Movie>();
        var groups = movies.GroupBy(Franchise, StringComparer.OrdinalIgnoreCase)
            .Where(g => !string.IsNullOrWhiteSpace(g.Key))
            .Select(group => new { Group = group, Ordered = group.All(m => Timeline(m).HasValue) })
            .Select(entry => new
            {
                Name = entry.Group.Key,
                Timeline = entry.Ordered,
                Ids = entry.Group.OrderBy(m => entry.Ordered ? Timeline(m) : null).ThenBy(m => m.PremiereDate?.Year ?? m.ProductionYear ?? int.MaxValue)
                    .ThenBy(m => m.PremiereDate).ThenBy(m => m.SortName, StringComparer.OrdinalIgnoreCase)
                    .DistinctBy(m => m.ProviderIds.GetValueOrDefault("Tmdb") ?? m.Id.ToString("N"))
                    .Select(m => m.Id.ToString("N")).ToArray()
            })
            .Where(g => g.Ids.Length > 1)
            .OrderByDescending(g => g.Ids.Length).ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase);
        return new OkObjectResult(groups.ToArray());
    }

    /// <summary>Returns the current server-wide scan and its findings.</summary>
    /// <returns>Scan status.</returns>
    [HttpGet("Integrity")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public IActionResult GetIntegrity() => new OkObjectResult(MediaIntegrity.Status());

    /// <summary>Stops the current scan.</summary>
    /// <returns>Current status.</returns>
    [HttpPost("Integrity/Stop")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public IActionResult StopIntegrity()
    {
        MediaIntegrity.Stop();
        return new OkObjectResult(MediaIntegrity.Status());
    }

    /// <summary>Starts a read-only media check.</summary>
    /// <param name="mode">Check duplicates, suspects, all or a single item.</param>
    /// <param name="itemId">Library item for a single-file check.</param>
    /// <param name="encoder">Server encoder.</param>
    /// <param name="lifetime">Server shutdown signal.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>Scan status.</returns>
    [HttpPost("Integrity")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<IActionResult> StartIntegrity(
        [FromQuery] string mode,
        [FromQuery] Guid? itemId,
        [FromServices] IMediaEncoder encoder,
        [FromServices] IHostApplicationLifetime lifetime,
        CancellationToken cancellationToken)
    {
        if (mode is not ("all" or "suspects" or "duplicates" or "item") || (mode == "item" && !itemId.HasValue))
        {
            return BadRequest();
        }

        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var query = db.BaseItems.AsNoTracking().Where(i => !i.IsVirtualItem && i.Path != null
            && (i.Type == typeof(Episode).FullName || i.Type == typeof(Movie).FullName));
        if (mode == "item")
        {
            query = query.Where(i => i.Id == itemId);
        }
        else if (mode == "suspects")
        {
            query = query.Where(i => i.RunTimeTicks == null || i.RunTimeTicks <= 0
                || !i.MediaStreams!.Any(s => s.StreamType == MediaStreamTypeEntity.Video)
                || !i.MediaStreams!.Any(s => s.StreamType == MediaStreamTypeEntity.Audio));
        }

        var paths = await query.OrderBy(i => i.Path).Select(i => new { i.Id, i.Path }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var files = paths.DistinctBy(i => i.Path).Select(i => new MediaIntegrity.Target(i.Id, i.Path!, Path.GetFileName(i.Path!))).ToList();
        if (mode == "item" && files.Count == 0)
        {
            return NotFound();
        }

        if (!MediaIntegrity.Start(files, mode, encoder.EncoderPath, lifetime.ApplicationStopping))
        {
            return Conflict();
        }

        return new OkObjectResult(MediaIntegrity.Status());
    }

    /// <summary>Checks indexed library metadata for possible issues.</summary>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>Summary and findings without filesystem paths.</returns>
    [HttpGet("Health")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<IActionResult> GetMediaHealth(CancellationToken cancellationToken)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var media = db.BaseItems.AsNoTracking().Where(i => !i.IsVirtualItem && i.Path != null
            && (i.Type == typeof(Episode).FullName || i.Type == typeof(Movie).FullName));
        var items = await media.Select(i => new
        {
            i.Id, i.Path, i.Name, i.SeriesId, i.SeriesName, i.ParentIndexNumber, i.IndexNumber, i.ProductionYear, i.RunTimeTicks,
            Range = i.Data != null && i.Data.Contains("IndexNumberEnd") ? i.Data : null,
            Video = i.MediaStreams!.Any(s => s.StreamType == MediaStreamTypeEntity.Video)
        }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var tracks = await media.SelectMany(i => i.MediaStreams!).Where(s => s.StreamType == MediaStreamTypeEntity.Audio)
            .Select(s => new { s.ItemId, s.Language, s.Title }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var audio = tracks.ToLookup(t => t.ItemId, t => SpanishAudio.Rank(t.Language, t.Title, true));
        var issues = new List<object>();
        var identified = items.Select(i =>
        {
            var parsed = i.SeriesId.HasValue && i.ParentIndexNumber != 0 && i.Range is null
                ? EpisodeIdentity.Parse(i.Path!) : null;
            if (parsed.HasValue && parsed.Value.Season == 1 && i.ParentIndexNumber is > 1 and not (19 or 20))
            {
                parsed = (i.ParentIndexNumber.Value, parsed.Value.Number);
            }

            return new
            {
                i.Id, i.Name, i.Path, i.SeriesId, i.SeriesName, i.ProductionYear, i.Video, i.RunTimeTicks, i.Range,
                ParentIndexNumber = parsed?.Season ?? i.ParentIndexNumber,
                IndexNumber = parsed?.Number ?? i.IndexNumber,
                Changed = parsed.HasValue && (parsed.Value.Number != i.IndexNumber || parsed.Value.Season != i.ParentIndexNumber)
            };
        }).ToList();
        foreach (var item in identified)
        {
            var name = item.SeriesId.HasValue
                ? $"{item.SeriesName} · S{item.ParentIndexNumber:D2}E{item.IndexNumber:D2} · {item.Name}"
                : $"{item.Name} ({item.ProductionYear})";
            var id = item.Id.ToString("N");
            if (item.Changed)
            {
                issues.Add(new { Kind = "number", Name = $"{item.SeriesName} · S{item.ParentIndexNumber:D2}E{item.IndexNumber:D2} ← {Path.GetFileName(item.Path)}", Id = id });
            }

            var rank = audio[item.Id].DefaultIfEmpty(-1).Max();
            if (!item.Video || item.RunTimeTicks is not > 0 || rank < 0)
            {
                issues.Add(new { Kind = "probe", Name = name, Id = id });
            }
            else if (rank < 3)
            {
                issues.Add(new { Kind = rank == 2 ? "unknown" : "missing", Name = name, Id = id });
            }
        }

        foreach (var season in identified.Where(i => i.SeriesId.HasValue && i.ParentIndexNumber > 0 && i.IndexNumber > 0)
                     .GroupBy(i => (i.SeriesId, i.ParentIndexNumber)))
        {
            var previous = 0;
            foreach (var item in season.OrderBy(i => i.IndexNumber))
            {
                var number = item.IndexNumber.GetValueOrDefault();
                if (number - previous > 1)
                {
                    var range = number - previous == 2 ? $"E{previous + 1:D2}" : $"E{previous + 1:D2}–E{number - 1:D2}";
                    var name = $"{item.SeriesName} · S{item.ParentIndexNumber:D2} · {range}";
                    issues.Add(new { Kind = "gap", Name = name, Id = item.SeriesId.GetValueOrDefault().ToString("N") });
                }

                previous = Math.Max(previous, number);
                if (item.Range is not null)
                {
                    using var json = JsonDocument.Parse(item.Range);
                    if (json.RootElement.TryGetProperty("IndexNumberEnd", out var end) && end.ValueKind == JsonValueKind.Number && end.TryGetInt32(out var last))
                    {
                        previous = Math.Max(previous, last);
                    }
                }
            }
        }

        return new OkObjectResult(new { Total = items.Count, Issues = issues });
    }

    // TMDB identifiers keep these groups independent of localized titles.
    private static int? Timeline(Movie movie) => movie.ProviderIds.GetValueOrDefault("Tmdb") switch
    {
        "1893" => 1, "1894" => 2, "1895" => 3, "348350" => 4, "330459" => 5,
        "11" => 6, "1891" => 7, "1892" => 8, "140607" => 9, "181808" => 10, "181812" => 11,
        "1771" => 101, "299537" => 102, "1726" => 103, "10138" => 104, "1724" => 105,
        "10195" => 106, "24428" => 107, "68721" => 108, "76338" => 109, "100402" => 110,
        "118340" => 111, "283995" => 112, "99861" => 113, "102899" => 114, "271110" => 115,
        "497698" => 116, "284054" => 117, "315635" => 118, "284052" => 119, "284053" => 120,
        "363088" => 121, "299536" => 122, "299534" => 123, "429617" => 124,
        _ => null
    };

    private static string? Franchise(Movie movie)
    {
        if (Timeline(movie) is int position)
        {
            return position > 100 ? "Marvel" : "Star Wars";
        }

        var title = movie.OriginalTitle ?? movie.Name;
        foreach (var prefix in new[] { "Dragon Ball", "Star Wars", "Harry Potter", "Pokémon", "Pokemon" })
        {
            if (title.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || movie.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return prefix == "Pokemon" ? "Pokémon" : prefix;
            }
        }

        return movie.CollectionName?.Trim();
    }
}
