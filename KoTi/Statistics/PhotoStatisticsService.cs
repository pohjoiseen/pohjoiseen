using System.Text.RegularExpressions;
using Holvi;
using Markdig;
using Microsoft.EntityFrameworkCore;

namespace KoTi.Statistics;

/// <summary>
/// How many different photos are used in how many published posts.
/// </summary>
public record PhotoStatistics(int Photos, int Posts);

/// <summary>
/// Counts photos used in published posts.  Goes through texts of all posts, so only done on request.
/// </summary>
public partial class PhotoStatisticsService(HolviDbContext dbContext)
{
    /// <summary>
    /// Folders with pictures which are not my own photos.
    /// </summary>
    private static readonly string[] ExcludedSets = ["Blog Pictures", "Coats of Arms"];

    /// <summary>
    /// Counts everything a published post shows: images in the text, title picture, title images of geo points.
    /// Each picture is counted once.  [text](picture:XXX) links are not images and are not counted.
    /// </summary>
    public async Task<PhotoStatistics> CountAsync()
    {
        var posts = await dbContext.Posts.AsNoTracking()
            .Where(p => !p.Draft)
            .Select(p => new { p.ContentMD, p.TitlePictureId, p.Geo })
            .ToListAsync();

        var ids = new HashSet<int>();
        foreach (var post in posts)
        {
            // through HTML, as images can be written both in Markdown and as <img> (same as in ContentFormatter)
            var html = CommentRegex().Replace(Markdown.ToHtml(post.ContentMD), "");
            foreach (Match match in ImageRegex().Matches(html))
            {
                ids.Add(int.Parse(match.Groups[1].Value));
            }

            if (post.TitlePictureId is { } titlePictureId)
            {
                ids.Add(titlePictureId);
            }

            foreach (var geo in post.Geo ?? [])
            {
                var match = PictureRegex().Match(geo.TitleImage ?? "");
                if (match.Success)
                {
                    ids.Add(int.Parse(match.Groups[1].Value));
                }
            }
        }

        // links to pictures which don't exist also drop out here
        var photos = (await dbContext.Pictures
                .Where(p => p.Set == null || !ExcludedSets.Contains(p.Set.Name))
                .Select(p => p.Id)
                .ToListAsync())
            .Count(ids.Contains);

        return new PhotoStatistics(photos, posts.Count);
    }

    [GeneratedRegex("<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex CommentRegex();

    [GeneratedRegex("<img\\s[^>]*?\\bsrc=[\"']picture:([0-9]+)")]
    private static partial Regex ImageRegex();

    [GeneratedRegex("^picture:([0-9]+)")]
    private static partial Regex PictureRegex();
}
