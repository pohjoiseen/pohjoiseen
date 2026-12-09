using Holvi;
using Holvi.Models;
using KoTi.Backlinks;
using Koti.Controllers.App;
using KoTi.ModelFactories;
using KoTi.Revisions;
using KoTi.Suggestions;
using KoTi.ViewModels;
using KoTi.ViewModels.Articles;
using Microsoft.AspNetCore.Mvc;

namespace KoTi.Controllers.App.Articles;

[Route("[controller]")]
public class ArticlesController(ArticleViewModelFactory modelFactory, HolviDbContext dbContext, SuggestionService suggestionService, RevisionService revisionService,
    BacklinkService backlinkService)
    : AbstractContentController<Article, ArticleViewModel, ArticleFormViewComponent>(modelFactory, suggestionService, revisionService, backlinkService)
{
    protected override string Kind => Suggestion.Article;

    [HttpGet]
    public IActionResult Index()
    {
        return RedirectToAction("Index", new { language = Fennica3.Fennica3.Languages[0] });
    }
    
    [HttpGet("{language:length(2)}")]
    public IActionResult Index(string language)
    {
        ViewData["Language"] = language;
        return View("Index");
    }
    
    [HttpGet("List/{componentId}/{language}")]
    public async Task<IActionResult> List(
        string componentId,
        string language,
        [FromQuery] int limit,
        [FromQuery] int offset,
        [FromQuery] string? articleSearch,
        [FromQuery] bool? linkOnly)
    {
        return ViewComponent("ArticleList", new { componentId, language, limit, offset, articleSearch, linkOnly });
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
            // create article
            var article = new Article
            {
                Language = model.Language,
                Name = model.Name,
                Title = model.Title,
                Draft = true,
            };
            dbContext.Articles.Add(article);
            await dbContext.SaveChangesAsync();

            Response.Headers.Append("HX-Redirect", Url.Action("Edit", new { id = article.Id, language = article.Language }));
        }
 
        // the view renders a <dialog>, make sure it is opened
        Response.Headers.Append("HX-Trigger-After-Swap", "{\"dialogopenmodal\":{\"target\":\"#create-article-dialog\"}}");

        return View("_Create", model);
    }

    [HttpDelete("{id}/{language}")]
    public async Task<IActionResult> Delete(int id, string language)
    {
        var article = await dbContext.Articles.FindAsync(id);
        if (article == null)
        {
            return NotFound();
        }
        
        var backlinks = await GetBacklinksAsync(id, BacklinksViewModel.Reasons.Deleted);
        await SuggestionService.RemoveForTargetAsync(Suggestion.Article, id);
        await RevisionRecorder.RemoveForTargetAsync(dbContext, Suggestion.Article, id);
        dbContext.Articles.Remove(article);
        await dbContext.SaveChangesAsync();
        
        return Deleted(backlinks, language);
    }
}