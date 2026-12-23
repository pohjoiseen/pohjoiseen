using System.Text.Json;
using Holvi.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Playwright;
using Tests.Infrastructure;
using static Microsoft.Playwright.Assertions;
using static Tests.Infrastructure.TestData;

namespace Tests.Browser;

/// <summary>
/// KoTi UI in a real browser.  Requires KoTi frontend to be built (cd KoTi/Frontend && bun run build).
/// </summary>
public class KoTiBrowserTests(BrowserFixture browser, KoTiLiveFactory factory) : IClassFixture<KoTiLiveFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<TestPage> OpenAsync(string url)
    {
        Assert.True(File.Exists(Path.Combine(factory.ContentRoot, "wwwroot/frontend/koti.js")),
            "KoTi frontend not built, run: cd KoTi/Frontend && bun run build");
        var t = await TestPage.CreateAsync(browser, factory);
        await t.Page.GotoAsync(url);
        return t;
    }

    [Fact]
    public async Task EditAndSavePost()
    {
        static string Json(object? o) => JsonSerializer.Serialize(o);
        string geoBefore, coatsOfArmsBefore;
        await using (var db = factory.OpenDb())
        {
            var post = await db.Posts.SingleAsync(p => p.Id == HelsinkiId, Ct);
            // (no icon is saved as default icon, same thing for maps)
            (geoBefore, coatsOfArmsBefore) = (Json(post.Geo!.Select(g => g with { Icon = g.Icon ?? "star" })), Json(post.CoatsOfArms));
        }

        await using var t = await OpenAsync($"/Posts/{HelsinkiId}/ru/");
        var page = t.Page;

        // Monaco editor with content
        var editor = page.Locator(".monaco-editor .view-lines");
        await Expect(editor).ToContainTextAsync("История города");

        // change title in properties form and append text in editor
        await page.Locator("#content-form input#title").FillAsync("Хельсинки (изменено)");
        await editor.ClickAsync();
        await page.Keyboard.PressAsync("Control+End");
        await page.Keyboard.TypeAsync("\nДобавлено в браузере.");

        // save, title in header gets updated
        var response = await page.RunAndWaitForResponseAsync(() => page.Locator("#save-button").ClickAsync(),
            r => r.Request.Method == "PUT");
        Assert.Equal(200, response.Status);
        await Expect(page.Locator("#header-title")).ToContainTextAsync("Хельсинки (изменено)");

        await using (var db = factory.OpenDb())
        {
            var post = await db.Posts.SingleAsync(p => p.Id == HelsinkiId, Ct);
            Assert.Equal("Хельсинки (изменено)", post.Title);
            Assert.EndsWith("<!--/aside-->\nДобавлено в браузере.", post.ContentMD.Replace("\r\n", "\n"));
            // everything else is kept as is, incl. what is edited by web components
            Assert.Equal("Столица **Финляндии** и её крупнейший город.", post.Description);
            Assert.Equal(LandscapeId, post.TitlePictureId);
            Assert.Equal(coatsOfArmsBefore, Json(post.CoatsOfArms));
            Assert.Equal(geoBefore, Json(post.Geo));
        }

        Assert.Empty(t.Errors);
    }

    [Fact]
    public async Task CountPublishedPhotos()
    {
        await using var t = await OpenAsync("/");
        await t.Page.Locator("#photo-statistics-button").ClickAsync();
        await Expect(t.Page.Locator("#photo-statistics")).ToContainTextAsync("published posts");
        await Expect(t.Page.Locator("#photo-statistics-button")).ToHaveCountAsync(0);
        Assert.Empty(t.Errors);
    }

    [Fact]
    public async Task RenamePublishedPostAndCreateRedirect()
    {
        int id;
        await using (var db = factory.OpenDb())
        {
            var post = new Post { Name = "translit", Title = "Переименование", Language = "ru", Date = new DateOnly(2018, 2, 3), ContentMD = "Текст" };
            db.Posts.Add(post);
            await db.SaveChangesAsync(Ct);
            id = post.Id;
        }

        await using var t = await OpenAsync($"/Posts/{id}/ru/");
        var page = t.Page;
        await Expect(page.Locator(".monaco-editor .view-lines")).ToContainTextAsync("Текст");
        await page.Locator("#content-form input#name").FillAsync("proper-name");
        // saved from another tab than the one with the form
        await page.Locator("label[for='topleveltab-History']").ClickAsync();
        await page.Locator("#save-button").ClickAsync();

        var dialog = page.Locator("#url-changed-dialog");
        await Expect(dialog).ToBeVisibleAsync();
        await Expect(dialog.Locator(".url-changed-from")).ToHaveTextAsync("/ru/2018/02/03/translit/");
        await Expect(dialog.Locator(".url-changed-to")).ToHaveTextAsync("/ru/2018/02/03/proper-name/");
        await dialog.Locator("#url-changed-create-button").ClickAsync();
        await Expect(dialog.Locator("h2")).ToHaveTextAsync("Redirect created");
        await dialog.Locator(".cancel-btn").ClickAsync();
        await Expect(dialog).ToBeHiddenAsync();

        await using (var db = factory.OpenDb())
        {
            Assert.Equal($"post:{id}", (await db.Redirects.SingleAsync(r => r.UrlFrom == "/ru/2018/02/03/translit/", Ct)).UrlTo);
        }

        // another save does not ask again
        var response = await page.RunAndWaitForResponseAsync(() => page.Locator("#save-button").ClickAsync(),
            r => r.Request.Method == "PUT");
        Assert.Equal(200, response.Status);
        await Expect(dialog).ToBeHiddenAsync();

        Assert.Empty(t.Errors);
    }

    [Fact]
    public async Task BacklinksOnRequestAndOnMovingToDrafts()
    {
        int id;
        await using (var db = factory.OpenDb())
        {
            var post = new Post { Name = "to-drafts", Title = "В черновики", Language = "ru", Date = new DateOnly(2018, 2, 4), ContentMD = "Текст" };
            db.Posts.Add(post);
            await db.SaveChangesAsync(Ct);
            id = post.Id;
            db.Posts.Add(new Post { Name = "links-to-drafts", Title = "Со ссылкой", Language = "ru", Date = new DateOnly(2018, 2, 5), ContentMD = $"Вот [ссылка](post:{id})." });
            await db.SaveChangesAsync(Ct);
        }

        await using var t = await OpenAsync($"/Posts/{id}/ru/");
        var page = t.Page;
        await Expect(page.Locator(".monaco-editor .view-lines")).ToContainTextAsync("Текст");

        // with the button
        var dialog = page.Locator("#backlinks-dialog");
        await page.Locator("#backlinks-button").ClickAsync();
        await Expect(dialog).ToBeVisibleAsync();
        await Expect(dialog.Locator(".backlink h3 a")).ToHaveTextAsync("Со ссылкой");
        await Expect(dialog.Locator(".backlink mark")).ToHaveTextAsync($"post:{id}");
        await Expect(dialog.Locator(".alert")).ToHaveCountAsync(0);
        await dialog.Locator(".cancel-btn").ClickAsync();
        await Expect(dialog).ToBeHiddenAsync();

        // by itself after saving as a draft
        await page.Locator("#content-form input#draft").CheckAsync();
        await page.Locator("#save-button").ClickAsync();
        await Expect(dialog).ToBeVisibleAsync();
        await Expect(dialog.Locator(".alert")).ToContainTextAsync("is a draft now");
        await Expect(dialog.Locator(".backlink h3 a")).ToHaveTextAsync("Со ссылкой");
        await dialog.Locator(".cancel-btn").ClickAsync();
        await Expect(dialog).ToBeHiddenAsync();

        // deleting: backlinks again, then to the list
        page.Dialog += async (_, prompt) => await prompt.AcceptAsync("yes, please");
        await page.Locator("#content-form button.danger").ClickAsync();
        await Expect(dialog).ToBeVisibleAsync();
        await Expect(dialog.Locator(".alert")).ToContainTextAsync("has been deleted");
        await dialog.Locator(".cancel-btn").ClickAsync();
        await page.WaitForURLAsync("**/Posts/ru/");

        Assert.Empty(t.Errors);
    }

    [Fact]
    public async Task SaveConflictKeepsEditorUsable()
    {
        int id;
        await using (var db = factory.OpenDb())
        {
            var post = new Post { Name = "locking", Title = "Исходное", Language = "ru", Date = new DateOnly(2020, 6, 15), Draft = true, ContentMD = "Исходный текст." };
            db.Add(post);
            await db.SaveChangesAsync(Ct);
            id = post.Id;
        }

        await using var t = await OpenAsync($"/Posts/{id}/ru/");
        var page = t.Page;
        var editor = page.Locator(".monaco-editor .view-lines");
        await editor.ClickAsync();

        // meanwhile saved from elsewhere
        using var other = new HttpClient { BaseAddress = new Uri(factory.BaseUrl) };
        other.DefaultRequestHeaders.Add("HX-Request", "true");
        var otherDoc = await other.GetDocumentAsync($"/Posts/{id}/ru");
        var fields = new Dictionary<string, string>
        {
            ["Name"] = "locking", ["Title"] = "Пост (с другой машины)", ["Date"] = "2020-06-15", ["Language"] = "ru",
            ["ContentMD"] = "Сохранено с другой машины.",
            ["Version"] = otherDoc.QuerySelector("#content-form input[name=Version]")!.GetAttribute("value")!,
        };
        (await other.PutAsync($"/Posts/{id}/ru", new FormUrlEncodedContent(fields), Ct)).EnsureSuccessStatusCode();

        await page.Locator("#content-form input#title").FillAsync("Пост (здесь)");
        await editor.ClickAsync();
        await page.Keyboard.PressAsync("Control+End");
        await page.Keyboard.TypeAsync("\nНе должно потеряться.");

        // saving is rejected, repeatedly, with everything kept on the page and still editable
        for (var i = 0; i < 2; i++)
        {
            var response = await page.RunAndWaitForResponseAsync(() => page.Locator("#save-button").ClickAsync(),
                r => r.Request.Method == "PUT");
            Assert.Equal(409, response.Status);
            await Expect(page.Locator("#conflict-indicator")).ToContainTextAsync("Not saved");
            await Expect(page.Locator("#conflict-alert a")).ToHaveAttributeAsync("href", $"/Posts/{id}/ru/");
            await Expect(page.Locator("#content-form input#title")).ToHaveValueAsync("Пост (здесь)");
            await Expect(editor).ToContainTextAsync("Не должно потеряться." + (i > 0 ? " И это." : ""));
            await Expect(page.Locator("#save-button")).ToBeEnabledAsync();
            await editor.ClickAsync();
            await page.Keyboard.PressAsync("Control+End");
            await page.Keyboard.TypeAsync(" И это.");
        }

        await using (var db = factory.OpenDb())
        {
            var post = await db.Posts.SingleAsync(p => p.Id == id, Ct);
            Assert.Equal(("Пост (с другой машины)", "Сохранено с другой машины."), (post.Title, post.ContentMD));
        }

        Assert.Empty(t.Errors);
    }

    [Fact]
    public async Task CtrlSSavesFromFormFieldInAnyKeyboardLayout()
    {
        int id;
        await using (var db = factory.OpenDb())
        {
            var post = new Post { Name = "ctrl-s", Title = "Сохранение", Language = "ru", Date = new DateOnly(2018, 3, 1), Draft = true, ContentMD = "Текст" };
            db.Posts.Add(post);
            await db.SaveChangesAsync(Ct);
            id = post.Id;
        }

        await using var t = await OpenAsync($"/Posts/{id}/ru/");
        var page = t.Page;
        await Expect(page.Locator(".monaco-editor .view-lines")).ToContainTextAsync("Текст");

        // Latin layout, in a text field
        var title = page.Locator("#content-form input#title");
        await title.FillAsync("Раз");
        var response = await page.RunAndWaitForResponseAsync(() => page.Keyboard.PressAsync("Control+s"), r => r.Request.Method == "PUT");
        Assert.Equal(200, response.Status);

        // Russian layout, in a textarea: same physical key gives another letter.  Not left to the browser
        var description = page.Locator("#content-form textarea#description");
        await description.FillAsync("Два");
        response = await page.RunAndWaitForResponseAsync(async () => Assert.True(await description.EvaluateAsync<bool>(
                "el => !el.dispatchEvent(new KeyboardEvent('keydown', {key: 'ы', code: 'KeyS', ctrlKey: true, bubbles: true, cancelable: true}))")),
            r => r.Request.Method == "PUT");
        Assert.Equal(200, response.Status);

        await using (var db = factory.OpenDb())
        {
            var post = await db.Posts.SingleAsync(p => p.Id == id, Ct);
            Assert.Equal(("Раз", "Два"), (post.Title, post.Description));
        }

        Assert.Empty(t.Errors);
    }

    [Fact]
    public async Task SuggestionsDeclineAll()
    {
        int id;
        List<int> ids;
        await using (var db = factory.OpenDb())
        {
            var post = new Post { Name = "decline-all", Title = "Отклонить все", Language = "ru", Date = new DateOnly(2020, 6, 17), Draft = true, ContentMD = "Один, два, три." };
            db.Add(post);
            await db.SaveChangesAsync(Ct);
            id = post.Id;
            var suggestions = new[] { ("Один", "Раз"), ("два", "пара"), ("три", "трое"), ("четыре", "нет такого") }
                .Select(s => new Suggestion
                {
                    TargetType = Suggestion.Post, TargetId = id, Kind = "correction", OldText = s.Item1, NewText = s.Item2,
                    Batch = "browser", CreatedAt = DateTime.UtcNow
                }).ToList();
            db.AddRange(suggestions);
            await db.SaveChangesAsync(Ct);
            ids = suggestions.Select(s => s.Id).ToList();
        }

        await using var t = await OpenAsync($"/Posts/{id}/ru/");
        var page = t.Page;
        await Expect(page.Locator(".monaco-editor .view-lines")).ToContainTextAsync("Один");
        var tab = page.Locator("label[for='topleveltab-Suggestions']");
        await tab.ClickAsync();
        ILocator Card(int index) => page.Locator($"koti-suggestions .suggestion[data-id='{ids[index]}']");
        var declineAll = page.Locator("koti-suggestions .suggestions-decline-all");

        // one is accepted before, it is left alone
        await Card(0).Locator(".suggestion-accept").ClickAsync();
        await Expect(Card(0)).ToHaveAttributeAsync("data-state", "accepted");

        // asks first
        var accept = false;
        var questions = new List<string>();
        page.Dialog += async (_, dialog) =>
        {
            questions.Add(dialog.Message);
            if (accept) await dialog.AcceptAsync(); else await dialog.DismissAsync();
        };
        await declineAll.ClickAsync();
        await Expect(Card(1)).ToHaveAttributeAsync("data-state", "pending");
        Assert.Equal(["Decline all 3 pending suggestions?"], questions);

        // the rest is declined, incl. the one which does not apply
        accept = true;
        await declineAll.ClickAsync();
        foreach (var i in new[] { 1, 2, 3 })
        {
            await Expect(Card(i)).ToHaveAttributeAsync("data-state", "declined");
        }
        await Expect(Card(0)).ToHaveAttributeAsync("data-state", "accepted");
        await Expect(tab).ToHaveTextAsync("Suggestions (1)");
        await Expect(declineAll).ToBeHiddenAsync();
        await using (var db = factory.OpenDb())
        {
            Assert.Equal([SuggestionStatus.Pending, SuggestionStatus.Declined, SuggestionStatus.Declined, SuggestionStatus.Declined],
                (await db.Suggestions.Where(s => ids.Contains(s.Id)).OrderBy(s => s.Id).ToListAsync(Ct)).Select(s => s.Status));
        }

        // each can be taken back, and then there is something to decline again
        await Card(2).Locator(".suggestion-undo").ClickAsync();
        await Expect(Card(2)).ToHaveAttributeAsync("data-state", "pending");
        await Expect(declineAll).ToBeVisibleAsync();

        Assert.Empty(t.Errors);
    }

    [Fact]
    public async Task SuggestionsAcceptDeclineAndSave()
    {
        const string content = "Первый абзац с ашипкой.\n\nВторой абзац, поезда ходят.\n\nПовтор. Повтор.";
        int id;
        List<int> ids;
        await using (var db = factory.OpenDb())
        {
            var post = new Post { Name = "suggestions", Title = "Предложения", Language = "ru", Date = new DateOnly(2020, 6, 16), Draft = true, ContentMD = content };
            db.Add(post);
            await db.SaveChangesAsync(Ct);
            id = post.Id;
            Suggestion New(string kind, string oldText, string newText) => new()
            {
                TargetType = Suggestion.Post, TargetId = id, Kind = kind, OldText = oldText, NewText = newText,
                Comment = "Комментарий", Batch = "browser", CreatedAt = DateTime.UtcNow
            };
            var suggestions = new[]
            {
                New("correction", "ашипкой", "ошибкой"),
                // over several lines
                New("update", "поезда ходят.\n\nПовтор.", "поезда ходят. **Обновление**: уже нет.\n\nПовтор."),
                New("correction", "Первый абзац", "Начальный абзац"),
                // same place as the first one
                New("correction", "абзац с ашипкой", "абзац с очепяткой"),
            };
            db.AddRange(suggestions);
            await db.SaveChangesAsync(Ct);
            ids = suggestions.Select(s => s.Id).ToList();
        }

        await using var t = await OpenAsync($"/Posts/{id}/ru/");
        var page = t.Page;
        var editor = page.Locator(".monaco-editor .view-lines");
        await Expect(editor).ToContainTextAsync("ашипкой");
        var tab = page.Locator("label[for='topleveltab-Suggestions']");
        await Expect(tab).ToHaveTextAsync("Suggestions (4)");
        await tab.ClickAsync();

        ILocator Card(int index) => page.Locator($"koti-suggestions .suggestion[data-id='{ids[index]}']");
        async Task<string> EditorValue() => (await page.EvaluateAsync<string>(
            "document.querySelector('koti-content-editor').editor.getValue()")).Replace("\r\n", "\n");

        // word diff
        await Expect(Card(0).Locator(".suggestion-diff del")).ToHaveTextAsync("ашипкой");
        await Expect(Card(0).Locator(".suggestion-diff ins")).ToHaveTextAsync("ошибкой");
        await Expect(Card(1).Locator(".suggestion-diff ins")).ToHaveTextAsync(" **Обновление**: уже нет.");
        await Expect(Card(0)).ToHaveAttributeAsync("data-state", "pending");

        // accepting changes the text in the editor and selects it; the overlapping suggestion no longer applies
        await Card(0).Locator(".suggestion-accept").ClickAsync();
        await Expect(Card(0)).ToHaveAttributeAsync("data-state", "accepted");
        Assert.Equal(content.Replace("ашипкой", "ошибкой"), await EditorValue());
        Assert.Equal("ошибкой", await page.EvaluateAsync<string>(
            "(() => { const e = document.querySelector('koti-content-editor').editor; return e.getModel().getValueInRange(e.getSelection()); })()"));
        await Expect(Card(3)).ToHaveAttributeAsync("data-state", "stale");
        await Expect(Card(3).Locator(".suggestion-accept")).ToBeDisabledAsync();

        // undo puts the old text back
        await Card(0).Locator(".suggestion-undo").ClickAsync();
        await Expect(Card(0)).ToHaveAttributeAsync("data-state", "pending");
        await Expect(Card(3)).ToHaveAttributeAsync("data-state", "pending");
        Assert.Equal(content, await EditorValue());

        await Card(0).Locator(".suggestion-accept").ClickAsync();
        await Card(1).Locator(".suggestion-accept").ClickAsync();
        await Expect(Card(1)).ToHaveAttributeAsync("data-state", "accepted");
        var expected = content.Replace("ашипкой", "ошибкой").Replace("поезда ходят.", "поезда ходят. **Обновление**: уже нет.");
        Assert.Equal(expected, await EditorValue());

        // declining is saved right away, nothing else is until the page is saved
        await Card(2).Locator(".suggestion-decline").ClickAsync();
        await Expect(Card(2)).ToHaveAttributeAsync("data-state", "declined");
        await Expect(tab).ToHaveTextAsync("Suggestions (3)");
        await using (var db = factory.OpenDb())
        {
            Assert.Equal([SuggestionStatus.Pending, SuggestionStatus.Pending, SuggestionStatus.Declined, SuggestionStatus.Pending],
                await db.Suggestions.Where(s => s.TargetId == id).OrderBy(s => s.Id).Select(s => s.Status).ToListAsync(Ct));
            Assert.Equal(content, (await db.Posts.SingleAsync(p => p.Id == id, Ct)).ContentMD);
        }

        var response = await page.RunAndWaitForResponseAsync(() => page.Locator("#save-button").ClickAsync(),
            r => r.Request.Method == "PUT" && r.Url.Contains("/Posts/"));
        Assert.Equal(200, response.Status);
        await Expect(Card(0)).ToHaveAttributeAsync("data-state", "saved");
        await Expect(Card(1)).ToHaveAttributeAsync("data-state", "saved");
        await Expect(Card(3)).ToHaveAttributeAsync("data-state", "stale");
        await Expect(tab).ToHaveTextAsync("Suggestions (1)");
        await using (var db = factory.OpenDb())
        {
            Assert.Equal([SuggestionStatus.Accepted, SuggestionStatus.Accepted, SuggestionStatus.Declined, SuggestionStatus.Pending],
                await db.Suggestions.Where(s => s.TargetId == id).OrderBy(s => s.Id).Select(s => s.Status).ToListAsync(Ct));
            Assert.Equal(expected, (await db.Posts.SingleAsync(p => p.Id == id, Ct)).ContentMD.Replace("\r\n", "\n"));
        }

        Assert.Empty(t.Errors);
    }

    [Fact]
    public async Task HistoryCompareAndRestore()
    {
        int id, revisionId;
        await using (var db = factory.OpenDb())
        {
            var post = new Post { Name = "history", Title = "История", Language = "ru", Date = new DateOnly(2020, 6, 17), Draft = true, ContentMD = "Первая версия текста.\n\nВторой абзац." };
            db.Add(post);
            await db.SaveChangesAsync(Ct);
            id = post.Id;
            post.ContentMD = "Вторая версия текста.\n\nВторой абзац.";
            await KoTi.ModelFactories.ContentVersioning.SaveVersionedAsync(db, post, post.Version);
            revisionId = (await db.Revisions.Where(r => r.TargetId == id).OrderBy(r => r.Id).FirstAsync(Ct)).Id;
        }

        await using var t = await OpenAsync($"/Posts/{id}/ru/");
        var page = t.Page;
        await Expect(page.Locator(".monaco-editor .view-lines").First).ToContainTextAsync("Вторая версия");
        await page.Locator("label[for='topleveltab-History']").ClickAsync();
        await Expect(page.Locator("koti-history tr[data-id]")).ToHaveCountAsync(2);

        // side by side with the text in the editor
        await page.Locator($"koti-history tr[data-id='{revisionId}'] .history-compare").ClickAsync();
        var dialog = page.Locator("koti-history dialog");
        await Expect(dialog).ToBeVisibleAsync();
        await Expect(dialog.Locator(".editor.original .view-lines")).ToContainTextAsync("Первая версия");
        await Expect(dialog.Locator(".editor.modified .view-lines")).ToContainTextAsync("Вторая версия");

        // restoring only changes the editor
        await dialog.Locator(".history-restore").ClickAsync();
        await Expect(dialog).ToBeHiddenAsync();
        Assert.Equal("Первая версия текста.\n\nВторой абзац.", (await page.EvaluateAsync<string>(
            "document.querySelector('koti-content-editor').editor.getValue()")).Replace("\r\n", "\n"));
        await using (var db = factory.OpenDb())
        {
            Assert.StartsWith("Вторая версия", (await db.Posts.SingleAsync(p => p.Id == id, Ct)).ContentMD);
        }

        // and saving it makes it the newest version
        var response = await page.RunAndWaitForResponseAsync(() => page.Locator("#save-button").ClickAsync(),
            r => r.Request.Method == "PUT" && r.Url.Contains("/Posts/"));
        Assert.Equal(200, response.Status);
        await using (var db = factory.OpenDb())
        {
            Assert.StartsWith("Первая версия", (await db.Posts.SingleAsync(p => p.Id == id, Ct)).ContentMD);
        }

        Assert.Empty(t.Errors);
    }

    [Fact]
    public async Task CreatePost()
    {
        await using var t = await OpenAsync("/Posts/ru/");
        var page = t.Page;

        await page.Locator("#create-button").ClickAsync();
        var dialog = page.Locator("dialog#create-post-dialog");
        await Expect(dialog).ToBeVisibleAsync();
        await dialog.Locator("#create-post-name").FillAsync("from-browser");
        await dialog.Locator("#create-post-title").FillAsync("Из браузера");
        await dialog.Locator("#create-post-submit-button").ClickAsync();

        // redirected to editor
        await Expect(page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/Posts/[0-9]+/ru/$"));
        await Expect(page.Locator("#content-form input#title")).ToHaveValueAsync("Из браузера");

        Assert.Empty(t.Errors);
    }

    [Fact]
    public async Task LJCrosspost()
    {
        // expected byte counts, from the same endpoint the dialog uses
        var client = factory.CreateClient();
        async Task<int> ByteCount(string query) =>
            System.Text.Encoding.UTF8.GetByteCount(await client.GetStringAsync($"/Posts/{TurkuId}/ru/LJ/Html?{query}", Ct));
        static string Bytes(int count) => count.ToString("N0", System.Globalization.CultureInfo.GetCultureInfo("en-US")) + " bytes";

        await using var t = await OpenAsync($"/Posts/{TurkuId}/ru/");
        var page = t.Page;

        await page.Locator("label[for=topleveltab-Preview]").ClickAsync();
        await page.Locator("#lj-crosspost-button").ClickAsync();
        var dialog = page.Locator("dialog#lj-crosspost-dialog");
        await Expect(dialog).ToBeVisibleAsync();
        var editor = dialog.Locator(".monaco-editor .view-lines");
        var bytes = dialog.Locator(".lj-crosspost-bytes");
        await Expect(editor).ToContainTextAsync("<lj-raw>");
        var defaultBytes = Bytes(await ByteCount(""));
        await Expect(bytes).ToHaveTextAsync(defaultBytes);

        // settings change regenerates HTML
        await dialog.Locator("select[name=Galleries]").SelectOptionAsync("LJGallery");
        await Expect(editor).ToContainTextAsync("<lj-gallery");
        var galleryBytes = await ByteCount("Galleries=LJGallery");
        await Expect(bytes).ToHaveTextAsync(Bytes(galleryBytes));

        // hand edits update byte count (Cyrillic is 2 bytes)
        await editor.ClickAsync();
        await page.Keyboard.PressAsync("Control+End");
        await page.Keyboard.TypeAsync("ёж");
        await Expect(bytes).ToHaveTextAsync(Bytes(galleryBytes + 4));

        // changing settings after hand edits asks first: cancel keeps edits and settings
        var removeNewlines = dialog.Locator("input[name=RemoveNewlines]");
        page.Dialog += DismissOnce;
        await removeNewlines.ClickAsync();
        await Expect(removeNewlines).Not.ToBeCheckedAsync();
        await Expect(editor).ToContainTextAsync("ёж");

        // ...accept overwrites
        page.Dialog += AcceptOnce;
        await removeNewlines.ClickAsync();
        await Expect(removeNewlines).ToBeCheckedAsync();
        await Expect(editor).Not.ToContainTextAsync("ёж");
        await Expect(bytes).ToHaveTextAsync(Bytes(await ByteCount("Galleries=LJGallery&RemoveNewlines=true")));

        // closing removes the dialog, opening again starts with defaults
        await dialog.Locator(".cancel-btn").ClickAsync();
        await Expect(page.Locator("koti-lj-crosspost")).ToHaveCountAsync(0);
        await page.Locator("#lj-crosspost-button").ClickAsync();
        await Expect(dialog.Locator("select[name=Galleries]")).ToHaveValueAsync("Individual");
        await Expect(bytes).ToHaveTextAsync(defaultBytes);

        Assert.Empty(t.Errors);
        return;

        async void DismissOnce(object? sender, IDialog d)
        {
            page.Dialog -= DismissOnce;
            await d.DismissAsync();
        }

        async void AcceptOnce(object? sender, IDialog d)
        {
            page.Dialog -= AcceptOnce;
            await d.AcceptAsync();
        }
    }

    private async Task CreateFoldersAsync()
    {
        await using var db = factory.OpenDb();
        if (await db.PictureSets.AnyAsync(ps => ps.Name == "Lapland", Ct)) return;
        db.PictureSets.AddRange(new PictureSet { Name = "Lapland" }, new PictureSet { Name = "Lapinlahti" },
            new PictureSet { Name = "Helsinki" });
        await db.SaveChangesAsync(Ct);
    }

    // Search box filters folders, and only the results below it are reloaded: the input itself stays
    // (same element, focus and everything typed while a request was running)
    private static async Task SearchFoldersAsync(IPage page, ILocator panel)
    {
        var input = panel.Locator("input.picture-set-search-input");
        var folders = panel.Locator(".list button.folder");
        await Expect(folders).ToHaveCountAsync(3);
        await input.EvaluateAsync("el => el.dataset.testMarker = 'kept'");

        await input.PressSequentiallyAsync("lap");
        await Expect(folders).ToHaveCountAsync(2);
        await Expect(folders.Nth(0)).ToContainTextAsync("Lapinlahti");
        await Expect(input).ToBeFocusedAsync();
        await page.Keyboard.TypeAsync("l");
        await Expect(folders).ToHaveCountAsync(1);
        await Expect(folders).ToContainTextAsync("Lapland");
        await Expect(input).ToHaveValueAsync("lapl");
        await Expect(input).ToBeFocusedAsync();
        await Expect(input).ToHaveAttributeAsync("data-test-marker", "kept");
        // pictures without folder are still shown
        await Expect(panel.Locator(".list koti-picture")).Not.ToHaveCountAsync(0);
    }

    [Fact]
    public async Task SearchPictureFoldersInEditor()
    {
        await CreateFoldersAsync();
        await using var t = await OpenAsync($"/Posts/{TurkuId}/ru/");
        var page = t.Page;
        await page.Locator("label[for=topleveltab-Insert]").ClickAsync();
        var panel = page.Locator(".insert-picture .picture-list");

        await SearchFoldersAsync(page, panel);

        // going into a folder and back up keeps the search (remembered per panel)
        await panel.Locator("button.folder").ClickAsync();
        await Expect(panel.Locator("h3")).ToContainTextAsync("Lapland");
        await panel.Locator("h3 button").ClickAsync();
        await Expect(panel.Locator("input.picture-set-search-input")).ToHaveValueAsync("lapl");
        await Expect(panel.Locator(".list button.folder")).ToHaveCountAsync(1);

        Assert.Empty(t.Errors);
    }

    [Fact]
    public async Task SearchPictureFoldersInBrowser()
    {
        await CreateFoldersAsync();
        await using var t = await OpenAsync("/Pictures/Folders");
        var page = t.Page;
        var panel = page.Locator("#browse-pictures");

        await SearchFoldersAsync(page, panel);
        await Expect(page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("setSearch=lapl"));

        // Back from a folder restores the search, also in the input
        await panel.Locator("button.folder").ClickAsync();
        await Expect(panel.Locator("h3")).ToContainTextAsync("Lapland");
        await page.GoBackAsync();
        await Expect(panel.Locator("input.picture-set-search-input")).ToHaveValueAsync("lapl");
        await Expect(panel.Locator(".list button.folder")).ToHaveCountAsync(1);

        // and so does a full page load
        await page.ReloadAsync();
        await Expect(panel.Locator("input.picture-set-search-input")).ToHaveValueAsync("lapl");
        await Expect(panel.Locator(".list button.folder")).ToHaveCountAsync(1);

        Assert.Empty(t.Errors);
    }

    [Theory]
    [InlineData("/Posts/ru/", "turku")]
    [InlineData("/Articles/ru/", "about")]
    [InlineData("/Books/ru/", "lapland")]
    public async Task SearchContent(string url, string query)
    {
        await using var t = await OpenAsync(url);
        var page = t.Page;
        var input = page.Locator("input.picture-set-search-input");
        var items = page.Locator(".list koti-content-item");
        await Expect(items).Not.ToHaveCountAsync(0);
        await input.EvaluateAsync("el => el.dataset.testMarker = 'kept'");

        await input.PressSequentiallyAsync(query);
        await Expect(items).ToHaveCountAsync(1);
        await Expect(items).ToHaveAttributeAsync("name", new System.Text.RegularExpressions.Regex(query));
        await Expect(input).ToHaveValueAsync(query);
        await Expect(input).ToBeFocusedAsync();
        await Expect(input).ToHaveAttributeAsync("data-test-marker", "kept");

        Assert.Empty(t.Errors);
    }

    [Fact]
    public async Task UploadPictures()
    {
        await using var t = await OpenAsync("/Pictures/Upload/0");
        var page = t.Page;
        // as in a background tab, where animation frames don't run: uploading must still go on
        await page.EvaluateAsync("window.requestAnimationFrame = () => 0");

        await page.Locator("input.upload-hidden-button").SetInputFilesAsync(
        [
            new FilePayload { Name = "one.jpg", MimeType = "image/jpeg", Buffer = TestImages.Jpeg(1600, 1000) },
            new FilePayload { Name = "two.png", MimeType = "image/png", Buffer = TestImages.Png(400, 300) },
            // ignored
            new FilePayload { Name = "three.txt", MimeType = "text/plain", Buffer = "not a picture"u8.ToArray() },
        ]);

        // both uploaded, one by one
        var pictures = page.Locator("koti-picture");
        await Expect(pictures).ToHaveCountAsync(2);
        await Expect(pictures.Nth(0)).ToHaveAttributeAsync("picture-id", new System.Text.RegularExpressions.Regex("[0-9]+"));
        await Expect(pictures.Nth(1)).ToHaveAttributeAsync("picture-id", new System.Text.RegularExpressions.Regex("[0-9]+"));
        await Expect(pictures.Nth(0)).ToHaveAttributeAsync("state", "");

        await using var db = factory.OpenDb();
        var uploaded = await db.Pictures.Where(p => p.Filename == "one.jpg" || p.Filename == "two.png")
            .OrderBy(p => p.Filename).ToListAsync(Ct);
        Assert.Equal(["one.jpg", "two.png"], uploaded.Select(p => p.Filename));
        Assert.Equal((1600, 1000), (uploaded[0].Width, uploaded[0].Height));
        Assert.All(uploaded, p => Assert.Null(p.SetId));

        Assert.Empty(t.Errors);
    }

    [Fact]
    public async Task UploadNewVersionsOfPictures()
    {
        // as a subfolder, not to change top-level folders for other tests
        await CreateFoldersAsync();
        int setId;
        await using (var db = factory.OpenDb())
        {
            var parent = await db.PictureSets.SingleAsync(ps => ps.Name == "Helsinki", Ct);
            var set = new PictureSet { Name = "New versions", ParentId = parent.Id };
            db.PictureSets.Add(set);
            await db.SaveChangesAsync(Ct);
            setId = set.Id;
        }

        FilePayload Jpeg(string name, int width) =>
            new() { Name = name, MimeType = "image/jpeg", Buffer = TestImages.Jpeg(width, 600) };
        Task UploadAsync(TestPage t, params FilePayload[] files) =>
            t.Page.Locator("input.upload-hidden-button").SetInputFilesAsync(files);

        // first versions
        string[] ids;
        await using (var t = await OpenAsync($"/Pictures/Upload/{setId}"))
        {
            await UploadAsync(t, Jpeg("a.jpg", 800), Jpeg("b.jpg", 801));
            var pictures = t.Page.Locator("koti-picture");
            await Expect(pictures.Nth(1)).ToHaveAttributeAsync("picture-id", new System.Text.RegularExpressions.Regex("[0-9]+"));
            ids = [(await pictures.Nth(0).GetAttributeAsync("picture-id"))!, (await pictures.Nth(1).GetAttributeAsync("picture-id"))!];
            Assert.Empty(t.Errors);
        }

        // new versions, replaced: asked once, for the first one
        await using (var t = await OpenAsync($"/Pictures/Upload/{setId}"))
        {
            await UploadAsync(t, Jpeg("a.jpg", 900), Jpeg("c.jpg", 802), Jpeg("b.jpg", 901));
            var question = t.Page.Locator(".conflict-alert");
            await Expect(question).ToBeVisibleAsync();
            await Expect(question).ToContainTextAsync("a.jpg already exists");
            var pictures = t.Page.Locator("koti-picture");
            await Expect(pictures.Nth(0)).ToHaveAttributeAsync("state", "pending");
            await question.Locator(".replace-button").ClickAsync();
            await Expect(question).ToBeHiddenAsync();

            await Expect(pictures.Nth(2)).ToHaveAttributeAsync("state", "replaced");
            await Expect(pictures.Nth(0)).ToHaveAttributeAsync("state", "replaced");
            await Expect(pictures.Nth(0).Locator("span")).ToHaveTextAsync("UPD");
            await Expect(pictures.Nth(1)).ToHaveAttributeAsync("state", "");
            await Expect(pictures.Nth(0)).ToHaveAttributeAsync("picture-id", ids[0]);
            await Expect(pictures.Nth(2)).ToHaveAttributeAsync("picture-id", ids[1]);
            Assert.Empty(t.Errors);
        }

        // and again, but uploaded as new
        await using (var t = await OpenAsync($"/Pictures/Upload/{setId}"))
        {
            await UploadAsync(t, Jpeg("a.jpg", 1000), Jpeg("b.jpg", 1001));
            var question = t.Page.Locator(".conflict-alert");
            await question.Locator(".rename-button").ClickAsync();
            var pictures = t.Page.Locator("koti-picture");
            await Expect(pictures.Nth(1)).ToHaveAttributeAsync("title", new System.Text.RegularExpressions.Regex("b-1.jpg"));
            await Expect(pictures.Nth(0)).ToHaveAttributeAsync("state", "");
            Assert.Empty(t.Errors);
        }

        await using (var db = factory.OpenDb())
        {
            Assert.Equal(["a.jpg", "b.jpg", "c.jpg", "a-1.jpg", "b-1.jpg"], await db.Pictures
                .Where(p => p.SetId == setId).OrderBy(p => p.Id).Select(p => p.Filename).ToListAsync(Ct));
            Assert.Equal(900, (await db.Pictures.SingleAsync(p => p.SetId == setId && p.Filename == "a.jpg", Ct)).Width);
        }
    }
}
