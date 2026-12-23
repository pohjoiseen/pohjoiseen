using Holvi.Models;
using Tests.Infrastructure;
using static Tests.Infrastructure.TestData;

namespace Tests.KoTiTests;

/// <summary>
/// Count of photos used in published posts.
/// </summary>
public class StatisticsTests(KoTiFactory factory) : IClassFixture<KoTiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<int> CountAsync()
    {
        var doc = await factory.CreateHtmxClient().GetDocumentAsync("/PhotoStatistics");
        return int.Parse(doc.QuerySelector("#photo-statistics b")!.TextContent);
    }

    [Fact]
    public async Task PhotosInPublishedPosts()
    {
        // 1 (also a title picture) and 7 in texts, several times, 3 also as a geo point image; not the coat of arms
        Assert.Equal(3, await CountAsync());

        await using var db = factory.OpenDb();
        var blogPictures = new PictureSet { Name = "Blog Pictures" };
        var coatsOfArms = new PictureSet { Name = "Coats of Arms" };
        var own = new PictureSet { Name = "2020" };
        foreach (var (id, set) in new[] { (101, blogPictures), (102, coatsOfArms), (103, own), (104, own), (105, own), (106, own), (107, own) })
        {
            var picture = Picture(id, $"p{id}.jpg", 3000, 2000, true);
            picture.Set = set;
            db.Pictures.Add(picture);
        }
        Post NewPost(string name, bool draft, string content, int? titlePictureId = null) => new()
        {
            Language = "ru", Name = name, Title = name, Date = new DateOnly(2023, 1, 1), Draft = draft,
            ContentMD = content, TitlePictureId = titlePictureId
        };
        // counted are only 103 and 104 (title picture): others are from excluded folders, only linked to,
        // commented out, nonexistent or in a draft
        db.Posts.Add(NewPost("statistics", false,
            "![](picture:101)\n![](picture:102)\n\n<p><img alt=\"x\" src=\"picture:103\" /></p>\n\n" +
            "[ссылка](picture:105)\n\n<!-- <img src=\"picture:106\" /> -->\n\n![](picture:9999)", 104));
        db.Posts.Add(NewPost("statistics-draft", true, "![](picture:107)"));
        await db.SaveChangesAsync(Ct);

        Assert.Equal(5, await CountAsync());
    }
}
