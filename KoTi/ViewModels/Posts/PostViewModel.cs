using Holvi.Models;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace KoTi.ViewModels.Posts;

public class PostViewModel : AbstractContentViewModel
{
    public override string KindLink => "post";
    public override string KindPlural => "Posts";

    public DateOnly Date { get; set; }
    
    public string Name { get; set; } = "";
    
    public bool Mini { get; set; }

    public string? Description { get; set; } = "";
    
    public string? DateDescription { get; set; } = "";
    public string? LocationDescription { get; set; } = "";
    public string? Address { get; set; } = "";
    public string? PublicTransport { get; set; } = "";
    
    public int? TitlePictureId { get; set; }
    public int? TitleImageOffsetY { get; set; }
    public bool TitleImageInText { get; set; }
    public string? TitleImageCaption { get; set; }
    
    public int? BookId { get; set; }

    public IList<Post.CoatOfArms> CoatsOfArms { get; set; } = new List<Post.CoatOfArms>();
    public IList<Post.GeoPoint> Geo { get; set; } = new List<Post.GeoPoint>();
    
    /// <summary>
    /// Set after a save which changed the URL of an already published post: its paths on the website
    /// before and after.  The form then offers to create a redirect.
    /// </summary>
    [BindNever]
    public string? UrlChangedFrom { get; set; }
    [BindNever]
    public string? UrlChangedTo { get; set; }

    public override string FennicaURL => $"/{Language}/{Date.ToString("yyyy")}/{Date.ToString("MM")}/{Date.ToString("dd")}/{Name}/";
}