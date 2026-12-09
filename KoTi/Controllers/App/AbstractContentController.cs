using Holvi.Models;
using KoTi.Backlinks;
using KoTi.Revisions;
using KoTi.ModelFactories;
using KoTi.Suggestions;
using KoTi.ViewModels;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Koti.Controllers.App;

public abstract class AbstractContentController<TEntity, TViewModel, TFormViewComponent>(
    IContentViewModelFactory<TViewModel, TEntity> modelFactory, SuggestionService suggestionService, RevisionService revisionService,
    BacklinkService backlinkService) : Controller
    where TEntity : IContentEntity where TViewModel : AbstractContentViewModel where TFormViewComponent : ViewComponent
{
    protected SuggestionService SuggestionService => suggestionService;

    /// <summary>
    /// "post", "article" or "book", as in pseudo-links.
    /// </summary>
    protected abstract string Kind { get; }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> EditAnyLanguage(int id)
    {
        var languages = await modelFactory.GetAllLanguagesAsync(id);
        if (languages.Count == 0)
        {
            return NotFound();
        }
        // an id is of one language version only
        return RedirectToAction("Edit", new {id, language = languages.First(l => l.Value == id).Key});
    }
    
    [HttpGet("{id:int}/{language}")]
    public async Task<IActionResult> Edit(int id, string language)
    {
        var model = await modelFactory.LoadAsync(id, language);
        if (model is not null)
        {
            model.Suggestions = await suggestionService.GetPendingAsync(model.KindLink, id);
            model.Revisions = await revisionService.ListAsync(model.KindLink, id);
            model.NextWithSuggestionsId = await suggestionService.GetNextTargetWithPendingAsync(model.KindLink, id);
        }
        
        ViewData["FormViewComponentType"] = typeof(TFormViewComponent);
        return View("~/Views/AbstractContent/Edit.cshtml", model);
    }

    [HttpPut("{id:int}/{language}")]
    public async Task<IActionResult> Save(int id, string language, TViewModel model)
    {
        if (ModelState.IsValid)
        {
            try
            {
                var wasPublished = (await backlinkService.GetTargetAsync(Kind, id))?.Draft == false;
                // saved together with the content, or not at all
                await suggestionService.MarkAcceptedAsync(model.KindLink, id, model.AcceptedSuggestionIds);
                var entity = await modelFactory.SaveAsync(id, language, model);
                if (entity is not null)
                {
                    model.Version = entity.Version;

                    // links to it from elsewhere are broken from now on, show them all
                    if (wasPublished && model.Draft)
                    {
                        var backlinks = await GetBacklinksAsync(id, BacklinksViewModel.Reasons.MovedToDrafts);
                        if (backlinks?.Backlinks.Count > 0)
                        {
                            ViewData["Backlinks"] = backlinks;
                        }
                    }
                }
            }
            catch (DbUpdateConcurrencyException)
            {
                // saved from elsewhere after this page was loaded (optimistic locking by version).
                // Render the form with everything as submitted, incl. the old version, so that
                // nothing is lost in the browser but saving from that page keeps failing
                Response.StatusCode = 409;
                ViewData["Conflict"] = true;
            }
        }
        else
        {
            Response.StatusCode = 400;
        }
        
        ViewData["FormViewComponentType"] = typeof(TFormViewComponent);
        return View("~/Views/AbstractContent/_Save.cshtml", model);
    }

    [HttpGet("{id:int}/{language}/Backlinks")]
    public async Task<IActionResult> Backlinks(int id, string language)
    {
        var model = await GetBacklinksAsync(id, BacklinksViewModel.Reasons.Requested);
        return model is null ? NotFound() : View("~/Views/AbstractContent/_Backlinks.cshtml", model);
    }

    protected async Task<BacklinksViewModel?> GetBacklinksAsync(int id, BacklinksViewModel.Reasons reason)
    {
        var target = await backlinkService.GetTargetAsync(Kind, id);
        if (target is null)
        {
            return null;
        }

        return new BacklinksViewModel
        {
            Kind = Kind,
            Id = id,
            Title = target.Value.Title,
            Draft = target.Value.Draft,
            Reason = reason,
            Backlinks = await backlinkService.FindAsync(Kind, id)
        };
    }

    /// <summary>
    /// Response to deleting from the edit page: to the list, but if something links to what has been deleted
    /// (to be found out before deleting), that is shown first.
    /// </summary>
    protected IActionResult Deleted(BacklinksViewModel? backlinks, string language)
    {
        var listUrl = Url.Action("Index", new { language });
        if (backlinks is null || backlinks.Backlinks.Count == 0)
        {
            Response.Headers.Append("HX-Redirect", listUrl);
            return NoContent();
        }

        backlinks.Reason = BacklinksViewModel.Reasons.Deleted;
        backlinks.CloseUrl = listUrl;
        Response.Headers.Append("HX-Retarget", "#backlinks-container");
        Response.Headers.Append("HX-Reswap", "innerHTML");
        return View("~/Views/AbstractContent/_Backlinks.cshtml", backlinks);
    }

    [HttpGet("{id:int}/{language}/copyTo/{targetLanguage}")]
    [HttpPost("{id:int}/{language}/copyTo/{targetLanguage}")]
    public async Task<IActionResult> CopyToLanguage(int id, string language, string targetLanguage)
    {
        ViewData["TargetLanguage"] = targetLanguage;
        var model = await modelFactory.LoadAsync(id, language);
        if (model is null)
        {
            return NotFound();
        }

        if (Request.Method == "POST")
        {
            var newEntityId = await modelFactory.CopyToLanguageAsync(id, language, targetLanguage);
            return RedirectToAction("Edit", new { id = newEntityId, language = targetLanguage });
        }

        //await modelFactory.SaveAsync(id, targetLanguage, model);
        //return RedirectToAction("Edit", new {id, language = targetLanguage});
        return View("~/Views/AbstractContent/CopyToLanguage.cshtml", model);
    }
}