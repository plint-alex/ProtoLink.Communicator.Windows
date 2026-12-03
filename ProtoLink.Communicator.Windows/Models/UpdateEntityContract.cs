namespace ProtoLink.Communicator.Windows.Models;

/// <summary>
/// Body for <c>POST api/Entities/UpdateEntity</c>.
/// Values must list every field for the new version — the API does not merge prior values.
/// </summary>
public class UpdateEntityContract
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public bool CodeIsUnique { get; set; }
    public List<Guid> ViewIds { get; set; } = new();
    public Guid? MainParentId { get; set; }
    public int Order { get; set; }
    public bool Hidden { get; set; }
    public List<AddValueContract> Values { get; set; } = new();
}
