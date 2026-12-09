namespace KoTi.ViewModels.Posts;

/// <summary>
/// Dialog after a save which changed the URL of a published post: first the offer to create a redirect
/// from the old URL, then the outcome of creating it.
/// </summary>
public class UrlChangedViewModel
{
    public int Id { get; set; }
    public string Language { get; set; } = "";
    public string UrlFrom { get; set; } = "";
    public string UrlTo { get; set; } = "";
    public bool Created { get; set; }
    public string? Error { get; set; }
}
