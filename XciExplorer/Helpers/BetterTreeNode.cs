using System.Windows.Forms;
using XciExplorer.Content;

namespace XciExplorer.Helpers;

public class BetterTreeNode : TreeNode
{
    public long Offset;
    public long Size;
    public string? ExpectedHash;
    public string? ActualHash;
    public long HashedRegionSize;

    /// <summary>
    /// The container file this node was built from, when the node stands for one.
    /// Names repeat across partitions, so selection has to use this instead of
    /// looking the text up in the file list.
    /// </summary>
    public ContentFile? File;

    public BetterTreeNode(string t)
    {
        Text = t;
    }
}
