namespace ProtoLink.Communicator.Windows.Services.Cloud;

/// <summary>
/// LCO2 Quick store Folders look: Local / Cloud inventory vs Combined union.
/// Cold start default = <see cref="Combined"/>.
/// </summary>
public enum FolderLookMode
{
    Local = 0,
    Cloud = 1,
    Combined = 2
}
