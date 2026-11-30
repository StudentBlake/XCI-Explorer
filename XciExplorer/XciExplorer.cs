﻿using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;
using XciExplorer.Content;
using XciExplorer.Crypto;
using CryptoKeys = XciExplorer.Crypto.Keys;
using XciExplorer.Helpers;

namespace XciExplorer;

public partial class XciExplorer : Form
{
    private Image?[] Icons = new Image?[16];
    private Nacp? CurrentNacp;
    private TitleMetadata? _primaryTitle;
    private IContentSource? _content;
    private XciContent? _xci;
    private ContentFile? _selectedFile;
    private string _extractTarget = "";
    private readonly WorkIndicator _work;
    private readonly string[] Language = new string[16] {
        "American English",
        "British English",
        "Japanese",
        "French",
        "German",
        "Latin American Spanish",
        "Spanish",
        "Italian",
        "Dutch",
        "Canadian French",
        "Portuguese",
        "Russian",
        "Korean",
        "Traditional Chinese",
        "Simplified Chinese",
        "???"
    };

    public XciExplorer()
    {
        InitializeComponent();
        _work = new WorkIndicator(StatusMain);

        B_SaveIcon.Enabled = false;
        B_Rename.Enabled = false;

        Text = $"XCI Explorer v{getAssemblyVersion()}";

        ClearDataLabels();

        Show();

        //MAC - Set Current Directory to application directory so it can find the keys
        String startupPath = Application.StartupPath;
        Directory.SetCurrentDirectory(startupPath);

        CryptoKeys.EnsureLoaded();
        if (CryptoKeys.HeaderKey is not { Length: >= 64 })
        {
            new CenterWinDialog(this);
            MessageBox.Show("header_key is missing from prod.keys.\nPlace a valid prod.keys file next to the executable to decrypt game data.", "XCI Explorer", MessageBoxButtons.OK);
        }

        //MAC - Set the double clicked file name into the UI and process file
        String[] args = Environment.GetCommandLineArgs();
        if (args.Length > 1)
        {
            TB_File.Text = args[1];
            Application.DoEvents();
            ProcessFile();
        }

    }

    private string getAssemblyVersion()
    {
        string assemblyVersion = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "0.0.0";
        string[] versionArray = assemblyVersion.Split('.');

        assemblyVersion = string.Join(".", versionArray.Take(3));

        return assemblyVersion;
    }

    // Clears the labels that describe the currently selected file.
    private void ClearDataLabels()
    {
        LB_SelectedData.Text = "";
        LB_DataOffset.Text = "";
        LB_DataSize.Text = "";
        LB_HashedRegionSize.Text = "";
        LB_ActualHash.Text = "";
        LB_ExpectedHash.Text = "";
    }

    // Reports the outcome of an action in the status bar; the window stays usable.
    private void SetStatus(string message, bool error = false)
    {
        LBL_Status.Text = message;
        LBL_Status.ForeColor = error ? Color.Firebrick : SystemColors.ControlText;
    }

    // Empties everything that describes the previously opened container.
    private void ClearContentUi()
    {
        CB_RegionName.Items.Clear();
        foreach (Control box in new Control[]
        {
            TB_TID, TB_Capacity, TB_MKeyRev, TB_SDKVer, TB_GameRev, TB_ProdCode, TB_Name, TB_Dev,
            TB_ROMSize, TB_ROMExactSize, TB_UsedSpace, TB_ExactUsedSpace,
        })
        {
            box.Text = "";
        }

        ShowGameIcon(null);
        Array.Clear(Icons, 0, Icons.Length);
        TV_Partitions.Nodes.Clear();
        CurrentNacp = null;
        _primaryTitle = null;
        B_Rename.Enabled = false;
    }

    // Shows the icon of the selected language, which is what gets saved.
    private void ShowGameIcon(Image? icon)
    {
        PB_GameIcon.BackgroundImage = icon;
        B_SaveIcon.Enabled = icon is not null;
    }

    // Strips the characters a Windows file name cannot hold.
    private static string SanitizeFileName(string name)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        StringBuilder cleaned = new(name.Length);
        foreach (char c in name)
        {
            cleaned.Append(invalid.Contains(c) ? '_' : c);
        }

        return cleaned.ToString().Trim();
    }

    private void ProcessFile()
    {
        ClearDataLabels();
        B_Extract.Enabled = false;

        _content?.Dispose();
        _content = null;
        _xci = null;

        try
        {
            IContentSource content = ContentFactory.Open(TB_File.Text);

            // The certificate of a game card and trimming a card only apply to
            // cards, not to eShop containers.
            bool isCard = content is XciContent;
            B_TrimXCI.Enabled = isCard;
            B_ExportCert.Enabled = isCard;
            B_ImportCert.Enabled = isCard;
            B_ViewCert.Enabled = isCard;
            B_ClearCert.Enabled = isCard;

            _content = content;
            _xci = content as XciContent;
            LoadContent();
            B_Rename.Enabled = _primaryTitle is not null;
            SetStatus($"Loaded {Path.GetFileName(TB_File.Text)}");
        }
        catch (Exception e)
        {
            TB_File.Text = null;
            ClearContentUi();
            CB_RegionName.Enabled = false;
            SetStatus($"Cannot open: {e.Message}", true);
        }
    }

    private void B_LoadROM_Click(object sender, EventArgs e)
    {
        OpenFileDialog openFileDialog = new()
        {
            Filter = "Switch Game File (*.xci, *.nsp, *.nsz)|*.xci;*.nsp;*.nsz|All Files (*.*)|*.*"
        };
        new CenterWinDialog(this);
        if (openFileDialog.ShowDialog() == DialogResult.OK)
        {
            TB_File.Text = openFileDialog.FileName;
            ProcessFile();
        }
    }

    // Loads the opened container: its file tree and its game information.
    private void LoadContent()
    {
        if (_content is null) return;

        ClearContentUi();
        CB_RegionName.Enabled = true;

        SetSizeLabels();

        if (_xci is null)
        {
            LoadContentTree();
        }
        else
        {
            LoadPartitionTree(_xci);
            B_TrimXCI.Enabled = !IsTrimmed();
        }

        ApplyContentInfo();
    }

    // Fills the size labels: the size of the file on disk and the space the
    // container itself reports as used, which for a game card is smaller than
    // the card when it is trimmed.
    private void SetSizeLabels()
    {
        long length = new FileInfo(TB_File.Text).Length;
        long used = _xci?.UsedSize ?? length;

        TB_ROMExactSize.Text = $"({length} bytes)";
        TB_ROMSize.Text = FormatSize(length);
        TB_ExactUsedSpace.Text = $"({used} bytes)";
        TB_UsedSpace.Text = FormatSize(used);
    }

    private static string FormatSize(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double value = bytes;
        int unit = 0;
        while (value >= 1024.0 && unit < units.Length - 1)
        {
            unit++;
            value /= 1024.0;
        }

        return $"{value:0.##} {units[unit]}";
    }

    // Reads the title information of the loaded container.
    private void ApplyContentInfo()
    {
        if (_content is null) return;

        TB_Capacity.Text = _xci is null ? "eShop" : Util.GetCapacity(_xci.CapacityId);

        IReadOnlyList<TitleMetadata> titles = _content.Titles;

        TitleMetadata? primary = titles.FirstOrDefault(t => t.Type == "Application")
            ?? titles.FirstOrDefault(t => t.Type == "Patch")
            ?? titles.FirstOrDefault(t => t.Type == "AddOnContent");

        _primaryTitle = primary;
        if (primary is not null)
        {
            TB_TID.Text = primary.TitleId;
        }

        Nacp? nacp = null;
        NcaFileSystem? sectionFs = null;
        NcaFile? nca = null;
        try
        {
            nca = _content.ControlNca;
            if (nca != null)
            {
                sectionFs = NcaFileSystem.Open(nca, 0);
                byte[]? source = sectionFs.Find("control.nacp");
                if (source != null)
                {
                    nacp = Nacp.Parse(source);
                }
            }
        }
        catch (Exception e) when (e is InvalidDataException or NotSupportedException or IOException)
        {
            // The control NCA is missing or cannot be decrypted without the
            // matching keys; the remaining information is still shown.
        }

        if (nacp != null)
        {
            CurrentNacp = nacp;
            for (int i = 0; i < nacp.Languages.Count; i++)
            {
                if (!nacp.Languages[i].IsPresent || CB_RegionName.Items.Contains(Language[i]))
                {
                    continue;
                }

                CB_RegionName.Items.Add(Language[i]);
                string iconName = $"icon_{Language[i].Replace(" ", "")}.dat";
                byte[]? iconData = sectionFs?.Find(iconName);
                if (iconData == null) continue;

                using MemoryStream ms = new(iconData);
                using Bitmap original = new(ms);
                Icons[i] = new Bitmap(original);
                ShowGameIcon(Icons[i]);
            }
        }

        TB_GameRev.Text = BuildRevisionText(titles, nacp?.Version ?? "");
        label12.Text = $"{titles.Count(t => t.Type == "Application")} BASE, {titles.Count(t => t.Type == "Patch")} UPD, {titles.Count(t => t.Type == "AddOnContent")} DLC";

        if (nacp != null)
        {
            TB_ProdCode.Text = nacp.ProductCode;
            if (TB_ProdCode.Text == "")
            {
                TB_ProdCode.Text = "No Prod. ID";
            }

            Nacp.Language? first = nacp.Languages.FirstOrDefault(l => l.IsPresent);
            if (first != null)
            {
                TB_Name.Text = first.Title;
                TB_Dev.Text = first.Author;
            }
        }
        else
        {
            TB_ProdCode.Text = "No Prod. ID";
        }

        if (nca != null)
        {
            TB_SDKVer.Text = $"{nca.Header.SdkMajor}.{nca.Header.SdkMinor}.{nca.Header.SdkMicro}.{nca.Header.SdkRevision}";
            TB_MKeyRev.Text = Util.GetMkey((byte)(nca.Header.AdjustedCryptoType + 1));
        }

        if (TB_Name.Text.Trim() != "")
        {
            CB_RegionName.SelectedIndex = 0;
        }
    }

    // Builds the multi title summary shown in the revision text box.
    private static string BuildRevisionText(IReadOnlyList<TitleMetadata> titles, string gameVersion)
    {
        var builder = new StringBuilder();
        builder.Append("GENERAL:").Append(Environment.NewLine);

        string general = gameVersion;
        TitleMetadata? patch = titles.FirstOrDefault(t => t.Type == "Patch");
        if (patch != null)
        {
            general += (general.Length > 0 ? " " : "") + $"(v{(double)patch.Version / 65536})";
        }

        // A container without a readable control NCA has no game version, and an
        // image with neither a version nor an update has nothing to show here;
        // say that instead of leaving the line blank.
        builder.Append(general.Length > 0 ? general : "EMPTY").Append(Environment.NewLine);

        AppendTitles(builder, titles, "Application", "BASE");
        AppendTitles(builder, titles, "Patch", "UPD");
        AppendTitles(builder, titles, "AddOnContent", "DLC");

        return builder.ToString().TrimEnd();
    }

    private static void AppendTitles(StringBuilder builder, IReadOnlyList<TitleMetadata> titles, string type, string label)
    {
        builder.Append(label).Append(':').Append(Environment.NewLine);

        bool any = false;
        foreach (TitleMetadata title in titles)
        {
            if (!string.Equals(title.Type, type, StringComparison.Ordinal)) continue;
            builder.Append($"[{title.TitleId}][v{title.Version}]").Append(Environment.NewLine);
            any = true;
        }

        if (!any)
        {
            builder.Append("EMPTY").Append(Environment.NewLine);
        }
    }

    //https://stackoverflow.com/questions/311165/how-do-you-convert-a-byte-array-to-a-hexadecimal-string-and-vice-versa
    public static string ByteArrayToString(byte[] ba)
    {
        return "0x" + Convert.ToHexString(ba).ToLowerInvariant();
    }

    public static string SHA256Bytes(byte[] ba)
    {
        return ByteArrayToString(SHA256.HashData(ba));
    }

    // True when the file holds nothing beyond the space the card reports as used.
    private bool IsTrimmed() => _xci is not null && _xci.UsedSize >= new FileInfo(TB_File.Text).Length;

    // Fills the partition tree of a game card with its partitions, the files
    // inside them and the section table of the largest program NCA. Every entry
    // carries the header hash the card stores for it.
    private void LoadPartitionTree(XciContent xci)
    {
        TV_Partitions.Nodes.Clear();
        TV_Parti = new TreeViewFileSystem();
        rootNode = new BetterTreeNode("root")
        {
            Offset = -1L,
            Size = -1L
        };
        TV_Partitions.Nodes.Add(rootNode);

        foreach (XciPartition partition in xci.Partitions)
        {
            TV_Parti.AddFile(
                $"{partition.Name}.hfs0",
                rootNode,
                partition.Header.AbsoluteOffset,
                partition.Header.Size,
                partition.Header.HashedRegionSize,
                ByteArrayToString(partition.Header.Hash),
                ActualHash(xci, partition.Header));

            BetterTreeNode node = TV_Parti.AddDir(partition.Name, rootNode);
            foreach (Hfs0Container.Entry entry in partition.Contents)
            {
                TV_Parti.AddFile(
                    entry.Name,
                    node,
                    entry.AbsoluteOffset,
                    entry.Size,
                    entry.HashedRegionSize,
                    ByteArrayToString(entry.Hash),
                    ActualHash(xci, entry));
            }
        }

        if (xci.BootFile is not ContentFile boot) return;

        TV_Parti.AddFile(boot.Name, rootNode, boot.ContainerOffset, boot.Size).File = boot;
        if (xci.BootSections.Count == 0) return;

        BetterTreeNode sections = TV_Parti.AddDir("boot", rootNode);
        foreach (ContentFile section in xci.BootSections)
        {
            TV_Parti.AddFile(section.Name, sections, section.ContainerOffset, section.Size).File = section;
        }
    }

    // Hash of the header region an entry declares as hashed; empty when the
    // data cannot be read.
    private static string ActualHash(XciContent xci, Hfs0Container.Entry entry)
    {
        try
        {
            return SHA256Bytes(xci.ReadHashedRegion(entry));
        }
        catch (IOException)
        {
            return "";
        }
    }


    // Fills the partition tree with the files of the loaded container.
    private void LoadContentTree()
    {
        TV_Partitions.Nodes.Clear();
        TV_Parti = new TreeViewFileSystem();
        rootNode = new BetterTreeNode("root")
        {
            Offset = -1L,
            Size = -1L
        };
        TV_Partitions.Nodes.Add(rootNode);

        if (_content is null) return;

        foreach (ContentFile file in _content.Files)
        {
            TV_Parti.AddFile(file.Name, rootNode, file.ContainerOffset, file.Size).File = file;
        }
    }


    private void TV_Partitions_AfterSelect(object sender, TreeViewEventArgs e)
    {
        if (TV_Partitions.SelectedNode is not BetterTreeNode betterTreeNode)
        {
            return;
        }

        if (betterTreeNode == rootNode || (betterTreeNode.Offset == -1 && betterTreeNode.Size == -1))
        {
            _selectedFile = null;
            LB_SelectedData.Text = "";
            LB_DataOffset.Text = "";
            LB_DataSize.Text = "";
            LB_HashedRegionSize.Text = "";
            LB_ExpectedHash.Text = "";
            LB_ActualHash.Text = "";
            B_Extract.Enabled = false;
            return;
        }

        // The node carries the file it was built from: matching the tree text
        // against the file list would pick the wrong one whenever the same name
        // appears in more than one partition.
        _selectedFile = betterTreeNode.File;
        selectedOffset = _selectedFile?.ContainerOffset ?? betterTreeNode.Offset;
        selectedSize = _selectedFile?.Size ?? betterTreeNode.Size;
        string? expectedHash = betterTreeNode.ExpectedHash;
        string? actualHash = betterTreeNode.ActualHash;
        long HashedRegionSize = betterTreeNode.HashedRegionSize;

        LB_DataOffset.Text = selectedOffset < 0
            ? "Offset: (in memory)"
            : $"Offset: 0x{selectedOffset:X}";
        LB_SelectedData.Text = e.Node?.Text ?? "";
        if (!backgroundWorker1.IsBusy)
        {
            B_Extract.Enabled = true;
        }

        LB_DataSize.Text = $"Size:   0x{selectedSize:X} ({FormatSize(selectedSize)})";

        if (HashedRegionSize != 0)
        {
            LB_HashedRegionSize.Text = $"HashedRegionSize: 0x{HashedRegionSize:X}";
        }
        else
        {
            LB_HashedRegionSize.Text = "";
        }

        if (!string.IsNullOrEmpty(expectedHash))
        {
            LB_ExpectedHash.Text = $"Header Hash: {expectedHash[..32]}";
        }
        else
        {
            LB_ExpectedHash.Text = "";
        }

        if (!string.IsNullOrEmpty(actualHash))
        {
            LB_ActualHash.Text = $"Actual Hash: {actualHash[..32]}";
            if (actualHash == expectedHash)
            {
                LB_ActualHash.ForeColor = Color.Green;
            }
            else
            {
                LB_ActualHash.ForeColor = Color.Red;
            }
        }
        else
        {
            LB_ActualHash.Text = "";
        }
    }

    private void B_ExportCert_Click(object sender, EventArgs e)
    {
        if (_xci is null || !File.Exists(TB_File.Text))
        {
            SetStatus("File not found", true);
            return;
        }

        SaveFileDialog saveFileDialog = new()
        {
            Filter = "gamecard_cert.dat (*.dat)|*.dat",
            FileName = "gamecard_cert.dat"
        };
        new CenterWinDialog(this);
        if (saveFileDialog.ShowDialog() != DialogResult.OK)
        {
            return;
        }

        try
        {
            File.WriteAllBytes(saveFileDialog.FileName, _xci.ReadCertificate());
            SetStatus($"Cert exported to {saveFileDialog.FileName}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetStatus($"Could not export the cert: {ex.Message}", true);
        }
    }

    private void B_ImportCert_Click(object sender, EventArgs e)
    {
        if (_xci is null || !File.Exists(TB_File.Text))
        {
            SetStatus("File not found", true);
            return;
        }

        OpenFileDialog openFileDialog = new()
        {
            Filter = "gamecard_cert (*.dat)|*.dat|All files (*.*)|*.*"
        };
        new CenterWinDialog(this);
        if (openFileDialog.ShowDialog() != DialogResult.OK)
        {
            return;
        }

        byte[] cert;
        try
        {
            cert = File.ReadAllBytes(openFileDialog.FileName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetStatus($"Could not read the cert: {ex.Message}", true);
            return;
        }

        if (cert.Length != XciContent.CertificateSize)
        {
            SetStatus($"A certificate is {XciContent.CertificateSize} bytes, this file is {cert.Length}", true);
            return;
        }

        if (!TryWriteCertificate(cert)) return;
        SetStatus($"Cert imported from {openFileDialog.FileName}");
    }

    private void B_ViewCert_Click(object sender, EventArgs e)
    {
        if (_xci is null || !File.Exists(TB_File.Text))
        {
            SetStatus("File not found", true);
            return;
        }

        CertForm cert = new(TB_File.Text, () => _xci is XciContent card
            ? card.ReadCertificate()
            : throw new InvalidOperationException("The card is no longer loaded."))
        {
            StartPosition = FormStartPosition.CenterParent,
        };
        cert.Show(this);
    }

    private void B_ClearCert_Click(object sender, EventArgs e)
    {
        if (_xci is null || !File.Exists(TB_File.Text))
        {
            SetStatus("File not found", true);
            return;
        }

        new CenterWinDialog(this);
        if (MessageBox.Show("The cert will be deleted permanently.\nContinue?", "XCI Explorer", MessageBoxButtons.YesNo) != DialogResult.Yes)
        {
            return;
        }

        byte[] cert = new byte[XciContent.CertificateSize];
        Array.Fill(cert, byte.MaxValue);
        if (!TryWriteCertificate(cert)) return;
        SetStatus("Cert deleted");
    }

    // Writes a certificate into the card, reporting a refused write in the
    // status bar instead of a dialog.
    private bool TryWriteCertificate(byte[] cert)
    {
        try
        {
            _xci!.WriteCertificate(cert);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            SetStatus($"Could not write the cert: {ex.Message}", true);
            return false;
        }
    }

    private void B_Extract_Click(object sender, EventArgs e)
    {
        // A compressed NSZ entry is extracted as the original NCA image.
        string suggestedName = LB_SelectedData.Text.EndsWith(".ncz", StringComparison.OrdinalIgnoreCase)
            ? Path.ChangeExtension(LB_SelectedData.Text, ".nca")
            : LB_SelectedData.Text;

        SaveFileDialog saveFileDialog = new SaveFileDialog
        {
            FileName = suggestedName
        };

        if (saveFileDialog.ShowDialog() != DialogResult.OK)
        {
            return;
        }

        if (backgroundWorker1.IsBusy)
        {
            return;
        }

        B_Extract.Enabled = false;
        B_LoadROM.Enabled = false;
        B_TrimXCI.Enabled = false;
        B_ImportCert.Enabled = false;
        B_ClearCert.Enabled = false;

        // The file the worker writes, so the completion report can name it:
        // RunWorkerCompletedEventArgs never carries the argument back.
        _extractTarget = saveFileDialog.FileName;
        backgroundWorker1.RunWorkerAsync(_extractTarget);
        _work.Start();
        SetStatus($"Extracting {Path.GetFileName(_extractTarget)} ...");
    }

    private void CB_RegionName_SelectedIndexChanged(object sender, EventArgs e)
    {
        int num = Array.FindIndex(Language, (string element) => element.StartsWith(CB_RegionName.Text, StringComparison.Ordinal));
        if (num < 0)
        {
            return;
        }

        // A title does not have to ship an icon for every language it declares;
        // show the first icon that does exist instead of an empty box.
        if (Icons[num] != null)
        {
            ShowGameIcon(Icons[num]);
        }
        else
        {
            for (int i = 0; i < CB_RegionName.Items.Count; i++)
            {
                if (Icons[i] == null)
                {
                    continue;
                }

                ShowGameIcon(Icons[i]);
                break;
            }
        }

        if (CurrentNacp != null && num < CurrentNacp.Languages.Count)
        {
            TB_Name.Text = CurrentNacp.Languages[num].Title;
            TB_Dev.Text = CurrentNacp.Languages[num].Author;
        }
    }

    private void B_TrimXCI_Click(object sender, EventArgs e)
    {
        if (_xci is null || !File.Exists(TB_File.Text))
        {
            SetStatus("File not found", true);
            return;
        }

        long used = _xci.UsedSize;
        long length = new FileInfo(TB_File.Text).Length;
        if (used >= length)
        {
            SetStatus("Nothing to trim: the card already ends where its data ends");
            return;
        }

        new CenterWinDialog(this);
        if (MessageBox.Show($"Trim the card from {length} to {used} bytes?\nThe unused space behind the last partition is discarded.\n\nContinue?", "XCI Explorer", MessageBoxButtons.YesNo) != DialogResult.Yes)
        {
            return;
        }

        // SetLength needs the card closed, which the content source keeps open.
        _content?.Dispose();
        _content = null;
        _xci = null;
        try
        {
            using FileStream fileStream = File.Open(TB_File.Text, FileMode.Open, FileAccess.Write);
            fileStream.SetLength(used);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetStatus($"Trim failed: {ex.Message}", true);
            ProcessFile();
            return;
        }

        ProcessFile();
        SetStatus($"Trimmed to {used} bytes");
    }

    private void LB_ExpectedHash_DoubleClick(object sender, EventArgs e)
    {
        if (TV_Partitions.SelectedNode is BetterTreeNode betterTreeNode
            && betterTreeNode.Offset != -1
            && betterTreeNode.ExpectedHash != null)
        {
            Clipboard.SetText(betterTreeNode.ExpectedHash);
        }
    }

    private void LB_ActualHash_DoubleClick(object sender, EventArgs e)
    {
        if (TV_Partitions.SelectedNode is BetterTreeNode betterTreeNode
            && betterTreeNode.Offset != -1
            && betterTreeNode.ActualHash != null)
        {
            Clipboard.SetText(betterTreeNode.ActualHash);
        }
    }

    private void TB_File_DragDrop(object sender, DragEventArgs e)
    {
        if (backgroundWorker1.IsBusy != true)
        {
            if (e.Data?.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
            {
                TB_File.Text = files[0];
                ProcessFile();
            }
        }
    }

    private void TB_File_DragEnter(object sender, DragEventArgs e)
    {
        if (backgroundWorker1.IsBusy)
        {
            return;
        }

        if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true)
        {
            e.Effect = DragDropEffects.Copy;
        }
        else
        {
            e.Effect = DragDropEffects.None;
        }
    }

    private void TABP_XCI_DragDrop(object sender, DragEventArgs e)
    {
        if (backgroundWorker1.IsBusy)
        {
            return;
        }

        if (e.Data?.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            TB_File.Text = files[0];
            ProcessFile();
        }
    }

    private void TABP_XCI_DragEnter(object sender, DragEventArgs e)
    {
        if (backgroundWorker1.IsBusy)
        {
            return;
        }

        if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true)
        {
            e.Effect = DragDropEffects.Copy;
        }
        else
        {
            e.Effect = DragDropEffects.None;
        }
    }

    private void backgroundWorker1_DoWork(object sender, DoWorkEventArgs e)
    {
        var worker = (BackgroundWorker?)sender;
        string fileName = (string?)e.Argument ?? "";
        if (fileName.Length == 0)
        {
            return;
        }

        // NSP and NSZ containers are read through the content source, so no
        // temporary files are involved.
        if (_content is not null && _selectedFile is not null)
        {
            using Stream source = _content.OpenRead(_selectedFile);
            using FileStream output = File.Create(fileName);

            // NSZ containers store the program NCA zstd compressed (.ncz).
            // Extract those as the original NCA image.
            if (_selectedFile.Name.EndsWith(".ncz", StringComparison.OrdinalIgnoreCase))
            {
                Ncz.Decompress(source, output);
                return;
            }

            CopyWithProgress(worker, source, output, _selectedFile.Size);
            return;
        }

        using FileStream fileStream = File.OpenRead(TB_File.Text);
        fileStream.Position = selectedOffset;

        using FileStream fileStream2 = File.Create(fileName);
        CopyWithProgress(worker, fileStream, fileStream2, selectedSize);
    }

    // Streams an extraction to its file, bounded by the length the selection
    // reported, and says how far it got so the status bar can follow along.
    // Without a known length the source is copied to its end and nothing is
    // reported.
    private static void CopyWithProgress(BackgroundWorker? worker, Stream source, Stream output, long total)
    {
        byte[] buffer = new byte[1 << 20];
        long done = 0;
        int last = -1;
        while (total <= 0 || done < total)
        {
            int want = total <= 0 ? buffer.Length : (int)Math.Min(buffer.Length, total - done);
            int read = source.Read(buffer, 0, want);
            if (read <= 0) break;

            output.Write(buffer, 0, read);
            done += read;
            if (total <= 0 || worker is null) continue;

            int percent = (int)Math.Min(100, done * 100 / total);
            if (percent == last) continue;

            last = percent;
            worker.ReportProgress(percent);
        }
    }

    private void backgroundWorker1_RunWorkerCompleted(object sender, RunWorkerCompletedEventArgs e)
    {
        _work.Stop();

        bool isCard = _content is XciContent;
        B_Extract.Enabled = _content is not null;
        B_LoadROM.Enabled = true;
        B_TrimXCI.Enabled = isCard && !IsTrimmed();
        B_ImportCert.Enabled = isCard;
        B_ClearCert.Enabled = isCard;
        B_ExportCert.Enabled = isCard;
        B_ViewCert.Enabled = isCard;

        string target = _extractTarget;
        _extractTarget = "";

        if (e.Error != null)
        {
            SetStatus($"Extraction failed: {e.Error.Message}", true);
        }
        else if (e.Cancelled)
        {
            SetStatus("Extraction stopped");
        }
        else if (target.Length > 0 && File.Exists(target))
        {
            SetStatus($"Extracted {new FileInfo(target).Length} bytes to {Path.GetFileName(target)}");
        }
        else
        {
            SetStatus("Nothing was extracted", true);
        }
    }

    // How far the running extraction has got, in whole percent.
    private void backgroundWorker1_ProgressChanged(object sender, ProgressChangedEventArgs e)
    {
        SetStatus($"Extracting ... {e.ProgressPercentage}%");
    }

    private void TABP_XCI_Click(object sender, EventArgs e)
    {

    }

    // Saves the icon that is currently shown for the selected language.
    private void B_SaveIcon_Click(object sender, EventArgs e)
    {
        if (PB_GameIcon.BackgroundImage is null)
        {
            SetStatus("No icon loaded", true);
            return;
        }

        string name = SanitizeFileName(TB_Name.Text);
        SaveFileDialog saveFileDialog = new()
        {
            Filter = "PNG image (*.png)|*.png",
            FileName = name.Length > 0 ? name + ".png" : "icon.png"
        };
        new CenterWinDialog(this);
        if (saveFileDialog.ShowDialog() != DialogResult.OK)
        {
            return;
        }

        try
        {
            PB_GameIcon.BackgroundImage.Save(saveFileDialog.FileName, ImageFormat.Png);
            SetStatus($"Icon saved to {saveFileDialog.FileName}");
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ExternalException)
        {
            SetStatus($"Could not save the icon: {ex.Message}", true);
        }
    }

    // Renames the opened file to "Name [title id][vversion].ext" from the
    // metadata of the selected language, the layout most tools expect.
    private void B_Rename_Click(object sender, EventArgs e)
    {
        if (_content is null || _primaryTitle is null || !File.Exists(TB_File.Text))
        {
            SetStatus("File not found", true);
            return;
        }

        string title = SanitizeFileName(TB_Name.Text);
        if (title.Length == 0)
        {
            title = _primaryTitle.TitleId;
        }

        string current = TB_File.Text;
        string target = Path.Combine(
            Path.GetDirectoryName(current) ?? "",
            BuildMetadataFileName(title, _primaryTitle.TitleId, _primaryTitle.Version, Path.GetExtension(current)));

        if (string.Equals(Path.GetFullPath(current), target, StringComparison.OrdinalIgnoreCase))
        {
            SetStatus("File already named after its metadata");
            return;
        }

        if (File.Exists(target))
        {
            SetStatus($"Already exists: {Path.GetFileName(target)}", true);
            return;
        }

        new CenterWinDialog(this);
        if (MessageBox.Show($"Rename to:\n\n{Path.GetFileName(target)}\n\nContinue?", "XCI Explorer", MessageBoxButtons.YesNo) != DialogResult.Yes)
        {
            return;
        }

        // The container keeps the file open, which blocks renaming it.
        _content.Dispose();
        _content = null;
        _xci = null;
        try
        {
            File.Move(current, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetStatus($"Rename failed: {ex.Message}", true);
            ProcessFile();
            return;
        }

        TB_File.Text = target;
        ProcessFile();
        SetStatus($"Renamed to {Path.GetFileName(target)}");
    }

    // Builds the conventional "Name [title id][vdisplay version].ext" file name
    // out of container metadata; an empty title falls back to the title id.
    public static string BuildMetadataFileName(string title, string titleId, int version, string extension)
    {
        string name = SanitizeFileName(title);
        return $"{(name.Length > 0 ? name : titleId)} [{titleId}][v{version}]{extension}";
    }

    private void label11_Click(object sender, EventArgs e)
    {

    }

}