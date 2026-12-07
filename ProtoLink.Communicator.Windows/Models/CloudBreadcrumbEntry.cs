namespace ProtoLink.Communicator.Windows.Models;

public class CloudBreadcrumbEntry
{
    /// <summary>Absolute index into the full <c>BreadcrumbPath</c> (NavigateToBreadcrumb).</summary>
    public int Index { get; set; }
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    /// <summary>CBR1: first crumb painted in the path strip (controls › separator).</summary>
    public bool IsLeading { get; set; }
}
