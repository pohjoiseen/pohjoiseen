using System.Text.RegularExpressions;
using Holvi;
using Holvi.Models;
using Microsoft.EntityFrameworkCore;

namespace KoTi.Backlinks;

/// <summary>
/// One place which links to a post, article or book: kind is "post", "article", "book" or "redirect".
/// </summary>
public record Backlink(string Kind, int Id, string Title, string Language, bool Draft, DateOnly? Date, IList<BacklinkOccurrence> Occurrences);

/// <summary>
/// A single link: where it is ("Text", "Description", geo point...), the link itself as written
/// and some text around it.
/// </summary>
public record BacklinkOccurrence(string Where, string Before, string Link, string After);

/// <summary>
/// Finds what links to a post, article or book with post:XXX/article:XXX/book:XXX pseudo-links: texts and
/// descriptions of posts, articles and books, links of geo points of posts, redirects.
/// </summary>
public class BacklinkService(HolviDbContext dbContext)
{
    private const int ContextLength = 80;

    /// <summary>
    /// Title of a post, article or book and whether it is a draft; null if there is none.
    /// </summary>
    public async Task<(string Title, bool Draft)?> GetTargetAsync(string kind, int id)
    {
        var target = kind switch
        {
            Suggestion.Post => await dbContext.Posts.Where(p => p.Id == id).Select(p => new { p.Title, p.Draft }).FirstOrDefaultAsync(),
            Suggestion.Article => await dbContext.Articles.Where(a => a.Id == id).Select(a => new { a.Title, a.Draft }).FirstOrDefaultAsync(),
            Suggestion.Book => await dbContext.Books.Where(b => b.Id == id).Select(b => new { b.Title, b.Draft }).FirstOrDefaultAsync(),
            _ => null
        };
        return target is null ? null : (target.Title, target.Draft);
    }

    /// <summary>
    /// Everything that links to the post, article or book, except for itself.  Posts first, newest on top,
    /// then articles, books and redirects.
    /// </summary>
    public async Task<IList<Backlink>> FindAsync(string kind, int id)
    {
        var link = $"{kind}:{id}";
        // "post:12" is not a link to post 1, and "blogpost:1" is not one either; an anchor is a part of the link
        var regex = new Regex($"(?<![A-Za-z0-9]){link}(?![0-9])(#[^\\s)\"'<>]*)?");
        var pattern = $"%{link}%";
        var backlinks = new List<Backlink>();

        // Geo is a JSON column, so candidates are picked with plain SQL
        var postIds = await dbContext.Database
            .SqlQuery<int>($"SELECT Id AS Value FROM Posts WHERE ContentMD LIKE {pattern} OR Description LIKE {pattern} OR Geo LIKE {pattern}")
            .ToListAsync();
        var posts = await dbContext.Posts.AsNoTracking()
            .Where(p => postIds.Contains(p.Id))
            .OrderByDescending(p => p.Date).ThenByDescending(p => p.Name)
            .ToListAsync();
        foreach (var post in posts.Where(p => kind != Suggestion.Post || p.Id != id))
        {
            var occurrences = FindInText(regex, "Text", post.ContentMD);
            occurrences.AddRange(FindInText(regex, "Description", post.Description));
            foreach (var geo in post.Geo ?? [])
            {
                var where = String.IsNullOrWhiteSpace(geo.Title) ? "Geo point" : $"Geo point «{geo.Title}»";
                occurrences.AddRange(FindInText(regex, where + ", description", geo.Description));
                occurrences.AddRange((geo.Links ?? [])
                    .Select(l => new { Link = l, Match = regex.Match(l.Path) })
                    .Where(l => l.Match.Success && l.Match.Index == 0)
                    .Select(l => new BacklinkOccurrence(where + ", link", l.Link.Label + " ", l.Match.Value, "")));
            }
            Add(Suggestion.Post, post.Id, post.Title, post.Language, post.Draft, post.Date, occurrences);
        }

        var articles = await dbContext.Articles.AsNoTracking()
            .Where(a => EF.Functions.Like(a.ContentMD, pattern))
            .OrderBy(a => a.Name)
            .ToListAsync();
        foreach (var article in articles.Where(a => kind != Suggestion.Article || a.Id != id))
        {
            Add(Suggestion.Article, article.Id, article.Title, article.Language, article.Draft, null,
                FindInText(regex, "Text", article.ContentMD));
        }

        var books = await dbContext.Books.AsNoTracking()
            .Where(b => EF.Functions.Like(b.ContentMD, pattern))
            .OrderBy(b => b.Name)
            .ToListAsync();
        foreach (var book in books.Where(b => kind != Suggestion.Book || b.Id != id))
        {
            Add(Suggestion.Book, book.Id, book.Title, book.Language, book.Draft, null,
                FindInText(regex, "Text", book.ContentMD));
        }

        var redirects = await dbContext.Redirects.AsNoTracking()
            .Where(r => EF.Functions.Like(r.UrlTo, link + "%"))
            .OrderBy(r => r.UrlFrom)
            .ToListAsync();
        foreach (var redirect in redirects)
        {
            var match = regex.Match(redirect.UrlTo);
            if (match.Success && match.Index == 0)
            {
                backlinks.Add(new Backlink("redirect", redirect.Id, redirect.UrlFrom, "", false, null,
                    [new BacklinkOccurrence("Redirect", "", match.Value, "")]));
            }
        }

        return backlinks;

        void Add(string sourceKind, int sourceId, string title, string language, bool draft, DateOnly? date, List<BacklinkOccurrence> occurrences)
        {
            // SQL only looked for a substring
            if (occurrences.Count > 0)
            {
                backlinks.Add(new Backlink(sourceKind, sourceId, title, language, draft, date, occurrences));
            }
        }
    }

    private static List<BacklinkOccurrence> FindInText(Regex regex, string where, string? text)
    {
        var occurrences = new List<BacklinkOccurrence>();
        if (String.IsNullOrEmpty(text))
        {
            return occurrences;
        }

        foreach (Match match in regex.Matches(text))
        {
            // context is within the paragraph
            var start = Math.Max(0, match.Index - ContextLength);
            var before = text[start..match.Index];
            var paragraphStart = before.LastIndexOf("\n\n", StringComparison.Ordinal);
            if (paragraphStart >= 0)
            {
                before = before[(paragraphStart + 2)..];
            }
            else if (start > 0)
            {
                before = "…" + before;
            }

            var end = Math.Min(text.Length, match.Index + match.Length + ContextLength);
            var after = text[(match.Index + match.Length)..end];
            var paragraphEnd = after.IndexOf("\n\n", StringComparison.Ordinal);
            if (paragraphEnd >= 0)
            {
                after = after[..paragraphEnd];
            }
            else if (end < text.Length)
            {
                after += "…";
            }

            occurrences.Add(new BacklinkOccurrence(where, before.Replace("\r", ""), match.Value, after.Replace("\r", "")));
        }

        return occurrences;
    }
}
