using Holvi;
using Holvi.Models;
using KoTi.ViewModels;
using KoTi.ViewModels.Posts;
using Microsoft.EntityFrameworkCore;

namespace KoTi.ModelFactories;

public class PostViewModelFactory(HolviDbContext dbContext, Fennica3.Helpers helpers) : IContentViewModelFactory<PostViewModel, Post>
{
    public async Task<IDictionary<string, int>> GetAllLanguagesAsync(int id)
    {
        var entity = await dbContext.Posts.FindAsync(id);
        if (entity is null)
        {
            return new Dictionary<string, int>();
        }

        return await dbContext.Posts
            .Where(p => p.Name == entity.Name && p.Date == entity.Date)
            .ToDictionaryAsync(p => p.Language, p => p.Id);
    }

    public async Task<PostViewModel?> LoadAsync(int id, string language)
    {
        var entity = await dbContext.Posts.FindAsync(id);
        if (entity is null || entity.Language != language)
        {
            return null;
        }

        var model = new PostViewModel
        {
            Id = entity.Id,
            Name = entity.Name,
            Date = entity.Date,
            Title = entity.Title,
            Language = language,
            Description = entity.Description,
            DateDescription = entity.DateDescription,
            LocationDescription = entity.LocationDescription,
            Address = entity.Address,
            PublicTransport = entity.PublicTransport,
            TitlePictureId = entity.TitlePictureId,
            TitleImageCaption = entity.TitleImageCaption,
            TitleImageInText = entity.TitleImageInText ?? false,
            TitleImageOffsetY = entity.TitleImageOffsetY,
            CoatsOfArms = entity.CoatsOfArms ?? new List<Post.CoatOfArms>(),
            Geo = entity.Geo ?? new List<Post.GeoPoint>(),
            ContentMD = entity.ContentMD,
            Draft = entity.Draft,
            Version = entity.Version,
            Mini = entity.Mini,
            BookId = entity.BookId,
            AllLanguages = await dbContext.Posts
                .Where(p => p.Name == entity.Name && p.Date == entity.Date)
                .ToDictionaryAsync(p => p.Language, p => p.Id)
        };

        // chronological, same as on the website
        var sameLanguage = dbContext.Posts.Where(p => p.Language == language);
        model.Previous = await sameLanguage
            .Where(p => p.Date < entity.Date || (p.Date == entity.Date && p.Name.CompareTo(entity.Name) < 0))
            .OrderByDescending(p => p.Date).ThenByDescending(p => p.Name)
            .Select(p => new AbstractContentViewModel.Neighbor(p.Id, p.Title))
            .FirstOrDefaultAsync();
        model.Next = await sameLanguage
            .Where(p => p.Date > entity.Date || (p.Date == entity.Date && p.Name.CompareTo(entity.Name) > 0))
            .OrderBy(p => p.Date).ThenBy(p => p.Name)
            .Select(p => new AbstractContentViewModel.Neighbor(p.Id, p.Title))
            .FirstOrDefaultAsync();
        return model;
    }

    public async Task<Post?> SaveAsync(int id, string language, PostViewModel model)
    {
        var entity = await dbContext.Posts.FindAsync(id);
        if (entity is null || entity.Language != language)
        {
            return null;
        }

        var wasPublished = !entity.Draft;
        var oldUrl = await GetUrlAsync(entity);

        entity.Name = model.Name;
        entity.Date = model.Date;
        entity.Title = model.Title;
        entity.Language = model.Language;
        entity.Description = model.Description ?? "";
        entity.DateDescription = model.DateDescription;
        entity.LocationDescription = model.LocationDescription;
        entity.Address = model.Address;
        entity.PublicTransport = model.PublicTransport;
        entity.TitlePictureId = model.TitlePictureId;
        entity.TitleImageCaption = model.TitleImageCaption;
        entity.TitleImageInText = model.TitleImageInText;
        entity.TitleImageOffsetY = model.TitleImageOffsetY;
        entity.CoatsOfArms = model.CoatsOfArms;
        entity.Geo = model.Geo;
        entity.ContentMD = model.ContentMD ?? "";
        entity.BookId = model.BookId;
        entity.Draft = model.Draft;
        entity.Mini = model.Mini;

        var newUrl = await GetUrlAsync(entity);
        if (newUrl != oldUrl)
        {
            // moved back to an earlier URL: the redirect from it to this post would now redirect to itself
            var newUrlNoSlash = newUrl.TrimEnd('/');
            var target = $"post:{id}";
            dbContext.Redirects.RemoveRange(await dbContext.Redirects
                .Where(r => (r.UrlFrom == newUrlNoSlash || r.UrlFrom == newUrlNoSlash + "/") &&
                            (r.UrlTo == target || r.UrlTo.StartsWith(target + "#")))
                .ToListAsync());
        }

        await dbContext.SaveVersionedAsync(entity, model.Version);

        // old URL of a published post is likely linked from somewhere, the page offers to redirect from it
        if (newUrl != oldUrl && wasPublished)
        {
            model.UrlChangedFrom = oldUrl;
            model.UrlChangedTo = newUrl;
        }
        return entity;
    }

    /// <summary>
    /// Path of the post on the website, as it is with the current (possibly not yet saved) values.
    /// </summary>
    public async Task<string> GetUrlAsync(Post post)
    {
        // not the entity itself: its Book is not necessarily loaded and is not updated yet after changing BookId
        return helpers.PostLink(new Post
        {
            Language = post.Language,
            Name = post.Name,
            Date = post.Date,
            BookId = post.BookId,
            Book = post.BookId is null ? null : await dbContext.Books.FindAsync(post.BookId)
        });
    }
    
    public async Task<int> CopyToLanguageAsync(int id, string language, string targetLanguage)
    {
        var entity = await dbContext.Posts.FindAsync(id);
        if (entity is null || entity.Language != language)
        {
            throw new Exception("Original entity not found");
        }

        var newEntity = new Post
        {
            ContentMD = entity.ContentMD,
            Draft = true,
            Language = targetLanguage,
            Name = entity.Name,
            Date = entity.Date,
            Title = entity.Title,
            Mini = entity.Mini,
            Description = entity.Description,
            Address = entity.Address,
            PublicTransport = entity.PublicTransport,
            DateDescription = entity.DateDescription,
            LocationDescription = entity.LocationDescription,
            TitlePictureId = entity.TitlePictureId,
            TitleImageCaption = entity.TitleImageCaption,
            TitleImageInText = entity.TitleImageInText,
            TitleImageOffsetY = entity.TitleImageOffsetY,
            CoatsOfArms = entity.CoatsOfArms?.Select(coa => new Post.CoatOfArms
            {
                Size = coa.Size,
                Url = coa.Url,
            }).ToList(),
            Geo = entity.Geo?.Select(g => new Post.GeoPoint
            {
                Title = g.Title,
                Subtitle = g.Subtitle,
                Lat = g.Lat,
                Lng = g.Lng,
                Zoom = g.Zoom,
                Icon = g.Icon,
                Description = g.Description,
                Anchor = g.Anchor,
                Maps = g.Maps,
                TitleImage = g.TitleImage,
                Links = g.Links,
            }).ToList(),
        };
        
        dbContext.Posts.Add(newEntity);
        await dbContext.SaveChangesAsync();
        return newEntity.Id;
    }
}