namespace KoTi.ViewModels;

/// <summary>
/// Number of posts, articles or books in a language: published ones and all including drafts.
/// </summary>
public record ContentCount(int Published, int Total)
{
    public override string ToString() => $"{Published}/{Total}";
}

public class HomeViewModel
{
    public int TotalPictures { get; set; }
    public required IDictionary<string, ContentCount> Posts { get; set; }
    public required IDictionary<string, ContentCount> Articles { get; set; }
    public required IDictionary<string, ContentCount> Books { get; set; }
    public required string Version { get; set; }
    public DateTime DatabaseLastPublishedAt { get; set; }
    public long DatabaseSize { get; set; }
    public required string S3Bucket { get; set; }
    public int PendingSuggestions { get; set; }
}