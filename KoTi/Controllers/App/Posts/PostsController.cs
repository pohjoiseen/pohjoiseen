using Holvi;
using Holvi.Models;
using KoTi.Backlinks;
using Koti.Controllers.App;
using KoTi.LiveJournal;
using KoTi.ModelFactories;
using KoTi.Revisions;
using KoTi.Suggestions;
using KoTi.ViewModels;
using KoTi.ViewModels.Posts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace KoTi.Controllers.App.Posts;

[Route("[controller]")]
public class PostsController(PostViewModelFactory modelFactory, HolviDbContext dbContext, LJCrosspostFormatter ljFormatter, SuggestionService suggestionService, RevisionService revisionService,
    BacklinkService backlinkService)
    : AbstractContentController<Post, PostViewModel, PostFormViewComponent>(modelFactory, suggestionService, revisionService, backlinkService)
{
    protected override string Kind => Suggestion.Post;

    [HttpGet]
    public IActionResult Index()
    {
        return RedirectToAction("Index", new { language = Fennica3.Fennica3.Languages[0] });
    }
    
    [HttpGet("{language:length(2):alpha}")]
    public IActionResult Index(string language)
    {
        ViewData["Language"] = language;
        return View("Index");
    }
    
    [HttpGet("List/{componentId}/{language}")]
    public IActionResult List(
        string componentId,
        string language,
        [FromQuery] int limit,
        [FromQuery] int offset,
        [FromQuery] string? postSearch,
        [FromQuery] bool? linkOnly)
    {
        return ViewComponent("PostList", new { componentId, language, limit, offset, postSearch, linkOnly });
    }
    
    [HttpGet("CoatOfArms")]
    public IActionResult CoatOfArms(int index, string url, int? size)
    {
        return ViewComponent("PostCoatOfArms", new { index, url, size });
    }
    
    [HttpGet("Geo")]
    public IActionResult Geo(int index)
    {
        return ViewComponent("PostGeo", new { index });
    }
    
    [HttpGet("Create/{language}")]
    [HttpPost("Create/{language}")]
    public async Task<IActionResult> Create(CreateContentViewModel model, string language)
    {
        model.Language = language;
        
        // do not validate on GET
        if (Request.Method == "GET")
        {
            ModelState.Clear();
        }
        
        if (Request.Method == "POST" && ModelState.IsValid)
        {
            // create post
            var post = new Post
            {
                Language = model.Language,
                Name = model.Name,
                Date = DateOnly.FromDateTime(DateTime.Now),
                Title = model.Title,
                Draft = true,
            };
            dbContext.Posts.Add(post);
            await dbContext.SaveChangesAsync();

            Response.Headers.Append("HX-Redirect", Url.Action("Edit", new { id = post.Id, language = post.Language }));
        }
 
        // the view renders a <dialog>, make sure it is opened
        Response.Headers.Append("HX-Trigger-After-Swap", "{\"dialogopenmodal\":{\"target\":\"#create-post-dialog\"}}");

        return View("_Create", model);
    }

    [HttpDelete("{id}/{language}")]
    public async Task<IActionResult> Delete(int id, string language)
    {
        var posts = await dbContext.Posts.FindAsync(id);
        if (posts == null)
        {
            return NotFound();
        }
        
        var backlinks = await GetBacklinksAsync(id, BacklinksViewModel.Reasons.Deleted);
        await SuggestionService.RemoveForTargetAsync(Suggestion.Post, id);
        await RevisionRecorder.RemoveForTargetAsync(dbContext, Suggestion.Post, id);
        dbContext.Posts.Remove(posts);
        await dbContext.SaveChangesAsync();
        
        return Deleted(backlinks, language);
    }

    /// <summary>
    /// Redirect from an earlier URL of the post, offered after a save which changed the URL.
    /// </summary>
    [HttpPost("{id:int}/{language}/Redirect")]
    public async Task<IActionResult> CreateRedirect(int id, string language, [FromForm] string? urlFrom)
    {
        var post = await dbContext.Posts.FindAsync(id);
        if (post is null || post.Language != language)
        {
            return NotFound();
        }

        urlFrom = urlFrom?.Trim() ?? "";
        var urlTo = await modelFactory.GetUrlAsync(post);
        var model = new UrlChangedViewModel { Id = id, Language = language, UrlFrom = urlFrom, UrlTo = urlTo };

        // Fennica3 disregards trailing slash when looking up redirects
        var urlFromNoSlash = urlFrom.TrimEnd('/');
        if (!urlFrom.StartsWith('/'))
        {
            model.Error = "Source must be a path starting with /";
        }
        else if (urlFromNoSlash == urlTo.TrimEnd('/'))
        {
            model.Error = "The post is at this URL again, no redirect is needed";
        }
        else if (await dbContext.Redirects.AnyAsync(r => r.UrlFrom == urlFromNoSlash || r.UrlFrom == urlFromNoSlash + "/"))
        {
            model.Error = "A redirect from this URL already exists";
        }
        else
        {
            dbContext.Redirects.Add(new Redirect { UrlFrom = urlFrom, UrlTo = $"post:{id}" });
            await dbContext.SaveChangesAsync();
            model.Created = true;
        }

        if (model.Error is not null)
        {
            Response.StatusCode = StatusCodes.Status400BadRequest;
        }
        return View("_UrlChanged", model);
    }

    [HttpGet("{id:int}/{language}/LJ")]
    public async Task<IActionResult> LJCrosspost(int id, string language)
    {
        var options = new LJCrosspostOptions();
        var html = await ljFormatter.FormatAsync(id, language, options);
        if (html is null)
        {
            return NotFound();
        }

        // the view renders a <dialog>, make sure it is opened
        Response.Headers.Append("HX-Trigger-After-Swap", "{\"dialogopenmodal\":{\"target\":\"#lj-crosspost-dialog\"}}");

        return View("_LJCrosspost", new LJCrosspostViewModel { Id = id, Language = language, Options = options, Html = html });
    }

    [HttpGet("{id:int}/{language}/LJ/Html")]
    public async Task<IActionResult> LJCrosspostHtml(int id, string language, [FromQuery] LJCrosspostOptions options)
    {
        var html = await ljFormatter.FormatAsync(id, language, options);
        if (html is null)
        {
            return NotFound();
        }

        return Content(html, "text/plain; charset=utf-8");
    }
}