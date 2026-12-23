using System.Net;
using Holvi.Models;
using Microsoft.EntityFrameworkCore;
using Tests.Infrastructure;
using static Tests.Infrastructure.TestData;

namespace Tests.KoTiTests;

/// <summary>
/// Posts, articles and books in KoTi, through HTTP like htmx would do it.  Editing in the browser is in Browser tests.
/// </summary>
public class ContentTests(KoTiFactory factory) : IClassFixture<KoTiFactory>
{
    private readonly HttpClient _client = factory.CreateNonRedirectingClient();
    private readonly HttpClient _htmx = factory.CreateHtmxClient();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static FormUrlEncodedContent Form(params (string, string)[] fields) =>
        new(fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2)));

    [Fact]
    public async Task Home()
    {
        var doc = await _client.GetDocumentAsync("/");
        var text = doc.Body!.TextContent;
        Assert.Contains("3.10", text);  // version
        Assert.Contains("test", text);  // bucket
        Assert.Equal("/ru/", doc.QuerySelector("#preview-link")!.GetAttribute("href"));
        Assert.Equal("https://fennica.pohjoiseen.fi/ru/", doc.QuerySelector("#live-link")!.GetAttribute("href"));

        // published/all
        await using var db = factory.OpenDb();
        var published = await db.Posts.CountAsync(p => p.Language == "ru" && !p.Draft, Ct);
        var total = await db.Posts.CountAsync(p => p.Language == "ru", Ct);
        Assert.True(published < total);
        Assert.Equal($"{published}/{total}", doc.QuerySelector("#posts-links a[href*='/ru'] b")!.TextContent);
        Assert.Equal("0/0", doc.QuerySelector("#posts-links a[href*='/fi'] b")!.TextContent);
    }

    [Theory]
    [InlineData("Posts", "Остров 26", "postSearch", "турку", "Турку")]
    [InlineData("Articles", "О проекте", "articleSearch", "draft", "Черновик статьи")]
    [InlineData("Books", "Лапландия", "bookSearch", "archi", "Архипелаг")]
    public async Task ListPages(string kind, string title, string searchParam, string search, string found)
    {
        static List<string?> Titles(AngleSharp.Dom.IDocument doc) =>
            doc.QuerySelectorAll("koti-content-item").Select(e => e.GetAttribute("title")).ToList();

        var doc = await _client.GetDocumentAsync($"/{kind}/ru");
        Assert.Contains(title, Titles(doc));

        // search, updates list via htmx
        var list = await _htmx.GetDocumentAsync($"/{kind}/List/list/ru?{searchParam}={search}&limit=25&offset=0");
        Assert.Equal([found], Titles(list));
    }

    [Theory]
    [InlineData("Posts", HelsinkiId, "Хельсинки")]
    [InlineData("Articles", AboutId, "О проекте")]
    [InlineData("Books", LaplandBookId, "Лапландия")]
    public async Task EditPage(string kind, int id, string title)
    {
        // without language, redirects to the language of that id
        var response = await _client.GetAsync($"/{kind}/{id}", Ct);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal($"/{kind}/{id}/ru/", response.Headers.Location!.ToString());

        // id of a version in another language
        if (kind == "Posts")
        {
            response = await _client.GetAsync($"/{kind}/{HelsinkiEnId}", Ct);
            Assert.Equal($"/{kind}/{HelsinkiEnId}/en/", response.Headers.Location!.ToString());
        }

        var doc = await _client.GetDocumentAsync($"/{kind}/{id}/ru");
        Assert.Equal(title, doc.QuerySelector("#content-form input#title")!.GetAttribute("value"));
        Assert.NotNull(doc.QuerySelector("koti-content-editor"));
        Assert.NotNull(doc.QuerySelector("textarea#content-md-initial"));
    }

    [Theory]
    [InlineData("Posts", TurkuId, "ru", HelsinkiId, DraftPostId)]  // by date
    [InlineData("Posts", HelsinkiEnId, "en", null, null)]  // only within the language
    [InlineData("Articles", AboutId, "ru", BlogIntroId, DraftArticleId)]  // by name
    [InlineData("Books", LaplandBookId, "ru", BigBookId, DraftBookId)]
    public async Task EditPageNavigation(string kind, int id, string language, int? previousId, int? nextId)
    {
        var doc = await _client.GetDocumentAsync($"/{kind}/{id}/{language}");
        Assert.Equal($"/{kind}/{language}/", doc.QuerySelector("#header-title a")!.GetAttribute("href"));
        Assert.Equal(previousId is null ? null : $"/{kind}/{previousId}/{language}/", doc.QuerySelector("#previous-link")?.GetAttribute("href"));
        Assert.Equal(nextId is null ? null : $"/{kind}/{nextId}/{language}/", doc.QuerySelector("#next-link")?.GetAttribute("href"));
    }

    [Fact]
    public async Task EditPostShowsAllLanguages()
    {
        var doc = await _client.GetDocumentAsync($"/Posts/{HelsinkiId}/ru");
        Assert.Equal($"/Posts/{HelsinkiEnId}/en/", doc.QuerySelector("koti-dropdown-option[href$='/en/']")!.GetAttribute("href"));
        Assert.Equal($"/Posts/{HelsinkiId}/ru/copyTo/fi/", doc.QuerySelector("koti-dropdown-option[muted]")!.GetAttribute("href"));
        Assert.Equal("Сенатская площадь", doc.QuerySelector("input[name='Geo[0][Title]']")!.GetAttribute("value"));
        Assert.NotNull(doc.QuerySelector($"input[name='CoatsOfArms[0][Url]'][value='picture:{CoatId}']"));
    }

    [Fact]
    public async Task CreateEditDeletePost()
    {
        // validation
        var response = await _htmx.PostAsync("/Posts/Create/ru", Form(("Name", ""), ("Title", "")), Ct);
        Assert.False(response.Headers.Contains("HX-Redirect"));

        // create, redirects to editing
        response = await _htmx.PostAsync("/Posts/Create/ru", Form(("Name", "new-post"), ("Title", "Новый пост")), Ct);
        var editUrl = response.Headers.GetValues("HX-Redirect").Single();
        Assert.Matches("^/Posts/[0-9]+/ru/$", editUrl);
        var id = Int32.Parse(editUrl.Split('/')[2]);
        await using (var db = factory.OpenDb())
        {
            var post = await db.Posts.SingleAsync(p => p.Id == id, Ct);
            Assert.Equal("new-post", post.Name);
            Assert.True(post.Draft);
            Assert.Equal(DateOnly.FromDateTime(DateTime.Now), post.Date);
            Assert.True(DateTime.UtcNow - post.UpdatedAt < TimeSpan.FromMinutes(1));
        }

        // save, like the editor would do it
        response = await _htmx.PutAsync(editUrl, Form(
            ("Name", "new-post"), ("Date", "2024-03-01"), ("Title", "Новый пост!"), ("Language", "ru"),
            ("Description", "Описание"), ("ContentMD", "## Текст\n\nПривет"), ("Draft", "false"), ("Mini", "true"),
            ("TitlePictureId", LandscapeId.ToString()), ("BookId", LaplandBookId.ToString()),
            ("CoatsOfArms[0][Url]", $"picture:{CoatId}"), ("CoatsOfArms[0][Size]", "100"),
            ("Geo[0][Lat]", "60.5"), ("Geo[0][Lng]", "25.5"), ("Geo[0][Maps][]", "index"), ("Geo[0][Maps][]", "osm"),
            ("Geo[0][Links][0][Path]", $"post:{TurkuId}"), ("Geo[0][Links][0][Label]", "Турку")), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        // title in header is updated out of band
        var saved = HttpClientExtensions.ParseHtml(await response.Content.ReadAsStringAsync(Ct));
        Assert.Contains("Новый пост!", saved.QuerySelector("#header-title")!.TextContent);

        await using (var db = factory.OpenDb())
        {
            var post = await db.Posts.SingleAsync(p => p.Id == id, Ct);
            Assert.Equal("Новый пост!", post.Title);
            Assert.Equal(new DateOnly(2024, 3, 1), post.Date);
            Assert.Equal("## Текст\n\nПривет", post.ContentMD);
            Assert.False(post.Draft);
            Assert.True(post.Mini);
            Assert.Equal(LandscapeId, post.TitlePictureId);
            Assert.Equal(LaplandBookId, post.BookId);
            Assert.Equal(new Post.CoatOfArms { Url = $"picture:{CoatId}", Size = 100 }, Assert.Single(post.CoatsOfArms!));
            var geo = Assert.Single(post.Geo!);
            Assert.Equal((60.5, 25.5), (geo.Lat, geo.Lng));
            Assert.Equal(["index", "osm"], geo.Maps!);
            Assert.Equal(new Post.Link { Path = $"post:{TurkuId}", Label = "Турку" }, Assert.Single(geo.Links!));
        }

        // now visible in preview, in the book
        var preview = await _client.GetDocumentAsync("/ru/lapland/new-post/");
        Assert.Equal("Новый пост!", preview.QuerySelector("h1")!.TextContent);
        Assert.Equal("текст", preview.QuerySelector("article h2")!.Id);

        // delete
        response = await _htmx.DeleteAsync($"/Posts/{id}/ru", Ct);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("/Posts/ru/", response.Headers.GetValues("HX-Redirect").Single());
        await using (var db = factory.OpenDb())
        {
            Assert.False(await db.Posts.AnyAsync(p => p.Id == id, Ct));
        }
    }

    [Fact]
    public async Task ChangingUrlOfPublishedPostOffersRedirect()
    {
        int id, bookPostId;
        await using (var db = factory.OpenDb())
        {
            var post = new Post { Name = "staroe-nazvanie", Title = "Пост", Language = "ru", Date = new DateOnly(2019, 3, 4) };
            var bookPost = new Post { Name = "in-book", Title = "В книге", Language = "ru", Date = new DateOnly(2019, 3, 5), BookId = LaplandBookId };
            db.Posts.AddRange(post, bookPost);
            await db.SaveChangesAsync(Ct);
            (id, bookPostId) = (post.Id, bookPost.Id);
        }

        var versions = new Dictionary<int, int> { [id] = 0, [bookPostId] = 0 };
        async Task<AngleSharp.Dom.IDocument> Save(int postId, string name, string date, bool draft = false, int? bookId = null)
        {
            var response = await _htmx.PutAsync($"/Posts/{postId}/ru", Form(("Name", name), ("Date", date), ("Title", "Пост"),
                ("Language", "ru"), ("Draft", draft.ToString()), ("BookId", bookId?.ToString() ?? ""),
                ("Version", (versions[postId]++).ToString())), Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return HttpClientExtensions.ParseHtml(await response.Content.ReadAsStringAsync(Ct));
        }
        Task<HttpResponseMessage> CreateRedirect(int postId, string from) =>
            _htmx.PostAsync($"/Posts/{postId}/ru/Redirect", Form(("urlFrom", from)), Ct);

        // nothing about URL changed, no offer
        var doc = await Save(id, "staroe-nazvanie", "2019-03-04");
        Assert.Null(doc.QuerySelector("#url-changed-dialog"));

        // new name: dialog comes out of band, with both URLs
        doc = await Save(id, "new-name", "2019-03-04");
        var dialog = doc.QuerySelector("#save-dialog-container[hx-swap-oob] #url-changed-dialog[data-open-on-load]")!;
        Assert.Equal("/ru/2019/03/04/staroe-nazvanie/", dialog.QuerySelector(".url-changed-from")!.TextContent);
        Assert.Equal("/ru/2019/03/04/new-name/", dialog.QuerySelector(".url-changed-to")!.TextContent);
        var button = dialog.QuerySelector("#url-changed-create-button")!;
        Assert.Equal($"/Posts/{id}/ru/Redirect/", button.GetAttribute("hx-post"));
        Assert.Equal("{\"urlFrom\":\"/ru/2019/03/04/staroe-nazvanie/\"}", button.GetAttribute("hx-vals"));

        // accepted
        var response = await CreateRedirect(id, "/ru/2019/03/04/staroe-nazvanie/");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Redirect created", await response.Content.ReadAsStringAsync(Ct));
        await using (var db = factory.OpenDb())
        {
            Assert.Equal($"post:{id}", (await db.Redirects.SingleAsync(r => r.UrlFrom == "/ru/2019/03/04/staroe-nazvanie/", Ct)).UrlTo);
        }
        // not twice, and not from where the post is
        response = await CreateRedirect(id, "/ru/2019/03/04/staroe-nazvanie");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("already exists", await response.Content.ReadAsStringAsync(Ct));
        response = await CreateRedirect(id, "/ru/2019/03/04/new-name");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("no redirect is needed", await response.Content.ReadAsStringAsync(Ct));

        // new date is a new URL too; the first redirect still leads to the post
        doc = await Save(id, "new-name", "2019-03-06");
        Assert.Equal("/ru/2019/03/04/new-name/", doc.QuerySelector(".url-changed-from")!.TextContent);
        (await CreateRedirect(id, "/ru/2019/03/04/new-name/")).EnsureSuccessStatusCode();

        // back to the very first URL: the redirect from it would lead to itself and is removed, the other one stays
        doc = await Save(id, "staroe-nazvanie", "2019-03-04");
        Assert.Equal("/ru/2019/03/06/new-name/", doc.QuerySelector(".url-changed-from")!.TextContent);
        await using (var db = factory.OpenDb())
        {
            Assert.Equal(["/ru/2019/03/04/new-name/"],
                await db.Redirects.Where(r => r.UrlTo == $"post:{id}").Select(r => r.UrlFrom).ToListAsync(Ct));
        }

        // made a draft together with the change: was published, still offered
        doc = await Save(id, "draft-name", "2019-03-04", draft: true);
        Assert.NotNull(doc.QuerySelector("#url-changed-dialog"));
        // but nothing for a post which was a draft
        doc = await Save(id, "draft-name-2", "2019-03-07", draft: true);
        Assert.Null(doc.QuerySelector("#url-changed-dialog"));

        // URL in a book has no date, only name or book matter
        doc = await Save(bookPostId, "in-book", "2019-04-01", bookId: LaplandBookId);
        Assert.Null(doc.QuerySelector("#url-changed-dialog"));
        doc = await Save(bookPostId, "in-book", "2019-04-01");
        Assert.Equal("/ru/lapland/in-book/", doc.QuerySelector(".url-changed-from")!.TextContent);
        Assert.Equal("/ru/2019/04/01/in-book/", doc.QuerySelector(".url-changed-to")!.TextContent);

        await using (var db = factory.OpenDb())
        {
            db.Redirects.RemoveRange(db.Redirects.Where(r => r.UrlTo == $"post:{id}"));
            db.Posts.RemoveRange(db.Posts.Where(p => p.Id == id || p.Id == bookPostId));
            await db.SaveChangesAsync(Ct);
        }
    }

    [Fact]
    public async Task Backlinks()
    {
        // loaded by htmx into the page
        async Task<AngleSharp.Dom.IDocument> Get(string url) =>
            HttpClientExtensions.ParseHtml(await _htmx.GetStringAsync(url, Ct));

        // post: from texts of other posts (in any language) and a geo point link
        var doc = await Get($"/Posts/{TurkuId}/ru/Backlinks");
        var dialog = doc.QuerySelector("#backlinks-dialog[data-open-on-load]")!;
        Assert.False(dialog.HasAttribute("onclose"));
        Assert.Contains($"Backlinks to Турку [post:{TurkuId}]", dialog.QuerySelector("h2")!.TextContent);
        Assert.Contains("3 links in 2 places", System.Text.RegularExpressions.Regex.Replace(dialog.TextContent, @"\s+", " "));
        Assert.Equal([$"post:{HelsinkiId}", $"post:{HelsinkiEnId}"],
            dialog.QuerySelectorAll(".backlink").Select(b => $"{b.GetAttribute("data-kind")}:{b.GetAttribute("data-id")}").Order());
        var helsinki = dialog.QuerySelector($".backlink[data-id='{HelsinkiId}']")!;
        Assert.Equal($"/Posts/{HelsinkiId}/ru/", helsinki.QuerySelector("h3 a[target=_blank]")!.GetAttribute("href"));
        Assert.Contains("ru; 2020-05-01", helsinki.QuerySelector("h3")!.TextContent);
        var occurrences = helsinki.QuerySelectorAll("li");
        Assert.Equal(2, occurrences.Length);
        Assert.Contains("Text: Хельсинки основан в 1550 году -- это [Турку](post:2) был столицей раньше.", occurrences[0].TextContent);
        Assert.Equal("post:2", occurrences[0].QuerySelector("mark")!.TextContent);
        Assert.Contains("Geo point «Сенатская площадь», link: Турку post:2", occurrences[1].TextContent);

        // article: from a post and a redirect
        doc = await Get($"/Articles/{AboutId}/ru/Backlinks");
        Assert.Equal([$"post:{HelsinkiId}", "redirect:"],
            doc.QuerySelectorAll(".backlink").Select(b => $"{b.GetAttribute("data-kind")}:{(b.GetAttribute("data-kind") == "redirect" ? "" : b.GetAttribute("data-id"))}"));
        Assert.Contains("Redirect: /old/about/", doc.QuerySelector(".backlink[data-kind=redirect]")!.TextContent);

        // anchors are a part of the link, a longer id is another link, link to itself does not count
        int id;
        await using (var db = factory.OpenDb())
        {
            var post = new Post
            {
                Name = "linking", Title = "Ссылки", Language = "ru", Date = new DateOnly(2017, 1, 1), Draft = true,
                ContentMD = $"[раз](post:{DraftPostId}0)\n\n<a href=\"post:{DraftPostId}#место\">два</a> и [книга](book:{LaplandBookId})",
                Description = $"Про [черновик](post:{DraftPostId})"
            };
            db.Posts.Add(post);
            await db.SaveChangesAsync(Ct);
            id = post.Id;
            post.ContentMD += $" [сам](post:{id})";
            await db.SaveChangesAsync(Ct);
        }

        doc = await Get($"/Posts/{DraftPostId}/ru/Backlinks");
        var backlink = Assert.Single(doc.QuerySelectorAll(".backlink"));
        Assert.Contains("; Draft]", backlink.QuerySelector("h3")!.TextContent);
        Assert.Equal([$"post:{DraftPostId}#место", $"post:{DraftPostId}"], backlink.QuerySelectorAll("mark").Select(m => m.TextContent));
        Assert.StartsWith("Text: <a href=\"post:", backlink.QuerySelector("li")!.TextContent);  // context does not leave the paragraph
        doc = await Get($"/Books/{LaplandBookId}/ru/Backlinks");
        Assert.Equal(id.ToString(), Assert.Single(doc.QuerySelectorAll(".backlink")).GetAttribute("data-id"));
        doc = await Get($"/Posts/{id}/ru/Backlinks");
        Assert.Empty(doc.QuerySelectorAll(".backlink"));
        Assert.Contains("Nothing links to this post", doc.Body!.TextContent);

        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync("/Posts/99999/ru/Backlinks", Ct)).StatusCode);

        await using (var db = factory.OpenDb())
        {
            db.Posts.RemoveRange(db.Posts.Where(p => p.Id == id));
            await db.SaveChangesAsync(Ct);
        }
    }

    [Theory]
    [InlineData("Posts")]
    [InlineData("Articles")]
    [InlineData("Books")]
    public async Task BacklinksAreShownOnMovingToDraftsAndDeleting(string kind)
    {
        int id, lonelyId, linkingId;
        var link = kind.ToLower().TrimEnd('s');
        await using (var db = factory.OpenDb())
        {
            object[] entities = kind switch
            {
                "Posts" => [.. new[] { "linked", "lonely" }.Select(n => new Post { Name = n, Title = "Цель", Language = "ru", Date = new DateOnly(2016, 1, 1) })],
                "Articles" => [.. new[] { "linked", "lonely" }.Select(n => new Article { Name = n, Title = "Цель", Language = "ru" })],
                _ => [.. new[] { "linked", "lonely" }.Select(n => new Book { Name = n, Title = "Цель", Language = "ru" })]
            };
            db.AddRange(entities);
            await db.SaveChangesAsync(Ct);
            (id, lonelyId) = (((IContentEntity)entities[0]).Id, ((IContentEntity)entities[1]).Id);
            var linking = new Post
            {
                Name = "linking-" + link, Title = "Ссылается", Language = "ru", Date = new DateOnly(2016, 1, 2),
                ContentMD = $"Смотри [сюда]({link}:{id})."
            };
            db.Posts.Add(linking);
            await db.SaveChangesAsync(Ct);
            linkingId = linking.Id;
        }

        async Task<AngleSharp.Dom.IDocument> Save(int entityId, bool draft, int version)
        {
            var response = await _htmx.PutAsync($"/{kind}/{entityId}/ru", Form(("Name", entityId == id ? "linked" : "lonely"), ("Date", "2016-01-01"),
                ("Title", "Цель"), ("Language", "ru"), ("Draft", draft.ToString()), ("Version", version.ToString())), Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return HttpClientExtensions.ParseHtml(await response.Content.ReadAsStringAsync(Ct));
        }

        // stays published: nothing
        var doc = await Save(id, false, 0);
        Assert.Null(doc.QuerySelector("#backlinks-dialog"));
        // to drafts: backlinks come out of band
        doc = await Save(id, true, 1);
        var dialog = doc.QuerySelector("#backlinks-container[hx-swap-oob] #backlinks-dialog[data-open-on-load]")!;
        Assert.Contains("was published and is a draft now", dialog.TextContent);
        Assert.Equal(linkingId.ToString(), Assert.Single(dialog.QuerySelectorAll(".backlink")).GetAttribute("data-id"));
        Assert.Contains($"Смотри [сюда]({link}:{id}).", dialog.TextContent);
        // was a draft already: nothing
        doc = await Save(id, true, 2);
        Assert.Null(doc.QuerySelector("#backlinks-dialog"));
        // to drafts with nothing linking to it: nothing either
        doc = await Save(lonelyId, true, 0);
        Assert.Null(doc.QuerySelector("#backlinks-dialog"));

        // deleting: straight to the list if nothing links to it
        var response = await _htmx.DeleteAsync($"/{kind}/{lonelyId}/ru", Ct);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal($"/{kind}/ru/", response.Headers.GetValues("HX-Redirect").Single());
        // otherwise backlinks first, to the list on closing them
        response = await _htmx.DeleteAsync($"/{kind}/{id}/ru", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(response.Headers.Contains("HX-Redirect"));
        Assert.Equal("#backlinks-container", response.Headers.GetValues("HX-Retarget").Single());
        Assert.Equal("innerHTML", response.Headers.GetValues("HX-Reswap").Single());
        dialog = HttpClientExtensions.ParseHtml(await response.Content.ReadAsStringAsync(Ct)).QuerySelector("#backlinks-dialog")!;
        Assert.Equal($"location.href = '/{kind}/ru/'", dialog.GetAttribute("onclose"));
        Assert.Contains("has been deleted", dialog.TextContent);
        Assert.Equal(linkingId.ToString(), Assert.Single(dialog.QuerySelectorAll(".backlink")).GetAttribute("data-id"));

        await using (var db = factory.OpenDb())
        {
            db.Posts.RemoveRange(db.Posts.Where(p => p.Id == linkingId));
            await db.SaveChangesAsync(Ct);
        }
    }

    [Fact]
    public async Task SaveWithValidationErrors()
    {
        var response = await _htmx.PutAsync($"/Posts/{TurkuId}/ru", Form(("Name", "turku"), ("Title", "Турку"),
            ("Date", "not a date"), ("Language", "ru")), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var doc = HttpClientExtensions.ParseHtml(await response.Content.ReadAsStringAsync(Ct));
        Assert.NotNull(doc.QuerySelector(".alert .validation-summary-errors"));
        await using var db = factory.OpenDb();
        Assert.Equal(new DateOnly(2020, 6, 15), (await db.Posts.SingleAsync(p => p.Id == TurkuId, Ct)).Date);
    }

    [Theory]
    [InlineData("Posts")]
    [InlineData("Articles")]
    [InlineData("Books")]
    public async Task SaveWithOutdatedVersionIsRejected(string kind)
    {
        int id;
        await using (var db = factory.OpenDb())
        {
            IContentEntity entity = kind switch
            {
                "Posts" => new Post { Name = "locking", Title = "Исходное", Language = "ru", Date = new DateOnly(2020, 6, 15), Draft = true },
                "Articles" => new Article { Name = "locking", Title = "Исходное", Language = "ru", Draft = true },
                _ => new Book { Name = "locking", Title = "Исходное", Language = "ru", Draft = true },
            };
            db.Add(entity);
            await db.SaveChangesAsync(Ct);
            id = (int)db.Entry(entity).Property("Id").CurrentValue!;
        }

        async Task<(string Title, int Version)> InDb()
        {
            await using var db = factory.OpenDb();
            return kind switch
            {
                "Posts" => await db.Posts.Where(p => p.Id == id).Select(p => ValueTuple.Create(p.Title, p.Version)).SingleAsync(Ct),
                "Articles" => await db.Articles.Where(a => a.Id == id).Select(a => ValueTuple.Create(a.Title, a.Version)).SingleAsync(Ct),
                _ => await db.Books.Where(b => b.Id == id).Select(b => ValueTuple.Create(b.Title, b.Version)).SingleAsync(Ct),
            };
        }
        Task<HttpResponseMessage> Save(string title, string version) => _htmx.PutAsync($"/{kind}/{id}/ru", Form(
            ("Name", "locking"), ("Title", title), ("Date", "2020-06-15"), ("Language", "ru"), ("ContentMD", "Текст"), ("Version", version)), Ct);

        // the same page opened in two places, with the same version
        var doc = await _client.GetDocumentAsync($"/{kind}/{id}/ru");
        var version = doc.QuerySelector("#content-form input[name=Version]")!.GetAttribute("value")!;
        var (_, versionBefore) = await InDb();
        Assert.Equal(versionBefore.ToString(), version);

        // saved from the first one, gets the new version for the next save
        var response = await Save("Первое", version);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var saved = HttpClientExtensions.ParseHtml(await response.Content.ReadAsStringAsync(Ct));
        var newVersion = saved.QuerySelector("input[name=Version]")!.GetAttribute("value")!;
        Assert.Equal((versionBefore + 1).ToString(), newVersion);
        Assert.Null(saved.QuerySelector("#conflict-alert"));

        // saving from the second one is rejected, and stays so; submitted values are kept in the form
        for (var i = 0; i < 2; i++)
        {
            response = await Save("Второе", version);
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            var rejected = HttpClientExtensions.ParseHtml(await response.Content.ReadAsStringAsync(Ct));
            Assert.Contains($"/{kind}/{id}/ru/", rejected.QuerySelector("#conflict-alert a[target=_blank]")!.GetAttribute("href"));
            Assert.NotNull(rejected.QuerySelector("#conflict-indicator[hx-swap-oob]"));
            Assert.Null(rejected.QuerySelector("#header-title"));
            Assert.Equal("Второе", rejected.QuerySelector("input#title")!.GetAttribute("value"));
            Assert.Equal(version, rejected.QuerySelector("input[name=Version]")!.GetAttribute("value"));
            Assert.Equal(("Первое", versionBefore + 1), await InDb());
        }

        // the first one can save further
        response = await Save("Третье", newVersion);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(("Третье", versionBefore + 2), await InDb());
    }

    [Fact]
    public async Task CopyPostToLanguage()
    {
        // confirmation page first
        var doc = await _client.GetDocumentAsync($"/Posts/{TurkuId}/ru/copyTo/fi");
        Assert.NotNull(doc.QuerySelector("form"));

        var response = await _htmx.PostAsync($"/Posts/{TurkuId}/ru/copyTo/fi", null, Ct);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var id = Int32.Parse(response.Headers.Location!.ToString().Split('/')[2]);

        await using var db = factory.OpenDb();
        var copy = await db.Posts.SingleAsync(p => p.Id == id, Ct);
        Assert.Equal(("fi", "turku", new DateOnly(2020, 6, 15), true), (copy.Language, copy.Name, copy.Date, copy.Draft));
        Assert.Equal("Турку", copy.Title);
        Assert.Single(copy.Geo!);
    }

    [Theory]
    [InlineData("Articles")]
    [InlineData("Books")]
    public async Task CreateEditDeleteArticleOrBook(string kind)
    {
        var response = await _htmx.PostAsync($"/{kind}/Create/ru", Form(("Name", "new-thing"), ("Title", "Новое")), Ct);
        var editUrl = response.Headers.GetValues("HX-Redirect").Single();
        var id = Int32.Parse(editUrl.Split('/')[2]);

        response = await _htmx.PutAsync(editUrl, Form(("Name", "new-thing"), ("Title", "Новое!"), ("Language", "ru"),
            ("ContentMD", "Текст"), ("Draft", "true")), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await using (var db = factory.OpenDb())
        {
            var saved = kind == "Articles"
                ? await db.Articles.Where(a => a.Id == id).Select(a => new { a.Title, a.ContentMD, a.Draft }).SingleAsync(Ct)
                : await db.Books.Where(b => b.Id == id).Select(b => new { b.Title, b.ContentMD, b.Draft }).SingleAsync(Ct);
            Assert.Equal(new { Title = "Новое!", ContentMD = "Текст", Draft = true }, saved);
        }

        response = await _htmx.DeleteAsync($"/{kind}/{id}/ru", Ct);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task DraftsArePreviewed()
    {
        var doc = await _client.GetDocumentAsync(DraftPostPath);
        Assert.Equal("Черновик", doc.QuerySelector("h1")!.TextContent);
        // Fennica3 static files are served as well
        (await _client.GetAsync("/css/style.css", Ct)).EnsureSuccessStatusCode();
        (await _client.GetAsync("/logo.svg", Ct)).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Api()
    {
        var post = await _client.GetStringAsync($"/api/Posts/{HelsinkiId}", Ct);
        Assert.Contains("\"name\":\"helsinki\"", post);
        var article = await _client.GetStringAsync($"/api/Articles/{AboutId}", Ct);
        Assert.Contains("\"name\":\"about\"", article);
        var picture = await _client.GetStringAsync($"/api/Pictures/{LandscapeId}", Ct);
        Assert.Contains("\"filename\":\"landscape.jpg\"", picture);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync("/api/Posts/9999", Ct)).StatusCode);
    }
}
