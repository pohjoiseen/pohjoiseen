using KoTi.Backlinks;

namespace KoTi.ViewModels;

/// <summary>
/// Dialog with everything that links to a post, article or book.
/// </summary>
public class BacklinksViewModel
{
    public enum Reasons
    {
        /// <summary>Asked for with the button.</summary>
        Requested,
        /// <summary>Was published, saved as a draft.</summary>
        MovedToDrafts,
        /// <summary>No longer exists.</summary>
        Deleted
    }

    /// <summary>"post", "article" or "book"</summary>
    public string Kind { get; set; } = "";
    public int Id { get; set; }
    public string Title { get; set; } = "";
    public bool Draft { get; set; }
    public Reasons Reason { get; set; }
    public IList<Backlink> Backlinks { get; set; } = [];

    /// <summary>
    /// Where to go when the dialog is closed, if the page under it is of no use anymore.
    /// </summary>
    public string? CloseUrl { get; set; }
}
