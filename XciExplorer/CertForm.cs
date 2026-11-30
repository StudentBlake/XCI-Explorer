using System;
using System.Drawing;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using XciExplorer.Content;

namespace XciExplorer;

/// <summary>
/// Shows the certificate area of a game card: what is in it, whether anything
/// is in it at all, and the actions that go with it. The bytes themselves are
/// readable through a hex dump.
/// </summary>
public sealed class CertForm : Form
{
    private readonly string _cardPath;
    private readonly Func<byte[]> _readCert;
    private readonly TableLayoutPanel _summary = new();
    private readonly FlowLayoutPanel _actions = new();
    private readonly RichTextBox _hexView = new();
    private readonly StatusStrip _statusBar = new();
    private readonly ToolStripStatusLabel _status = new();
    private readonly ToolTip _tips = new();
    private byte[] _cert = Array.Empty<byte>();

    /// <param name="sourcePath">The card the certificate is read from, for display.</param>
    /// <param name="readCert">Reads the certificate again, so a fresh import can be picked up.</param>
    public CertForm(string sourcePath, Func<byte[]> readCert)
    {
        ArgumentException.ThrowIfNullOrEmpty(sourcePath);
        ArgumentNullException.ThrowIfNull(readCert);

        _cardPath = sourcePath;
        _readCert = readCert;

        Text = $"Game card certificate - {Path.GetFileName(sourcePath)}";
        // Wide enough that a sixteen byte row shows without scrolling.
        ClientSize = new Size(730, 470);
        MinimumSize = new Size(560, 300);
        ShowIcon = false;
        StartPosition = FormStartPosition.CenterParent;

        _summary.Dock = DockStyle.Top;
        _summary.AutoSize = true;
        _summary.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        _summary.ColumnCount = 2;
        _summary.GrowStyle = TableLayoutPanelGrowStyle.AddRows;
        _summary.Padding = new Padding(10, 9, 10, 4);
        _summary.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _summary.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        _hexView.Dock = DockStyle.Fill;
        _hexView.ReadOnly = true;
        _hexView.WordWrap = false;
        _hexView.ScrollBars = RichTextBoxScrollBars.Both;
        _hexView.BorderStyle = BorderStyle.FixedSingle;
        _hexView.Margin = new Padding(10, 4, 10, 4);
        _hexView.Font = new Font("Consolas", 9.75f, FontStyle.Regular, GraphicsUnit.Point, 0);

        _actions.Dock = DockStyle.Bottom;
        _actions.AutoSize = true;
        _actions.FlowDirection = FlowDirection.RightToLeft;
        _actions.Padding = new Padding(8, 2, 8, 6);

        Button copy = MakeAction("Copy hex", CopyHex);
        Button save = MakeAction("Save as .dat...", SaveCert);
        Button reload = MakeAction("Reload", (_, _) => ReloadCertificate());
        Button close = MakeAction("Close", (_, _) => Close());
        _tips.SetToolTip(copy, "Copy the whole certificate as one hexadecimal string.");
        _tips.SetToolTip(save, "Write the certificate to a file, the format the import expects.");
        _tips.SetToolTip(reload, "Read the certificate from the card again.");
        _actions.Controls.AddRange(new Control[] { close, reload, save, copy });

        _status.AutoSize = true;
        _statusBar.Items.Add(_status);

        CancelButton = close;

        Controls.Add(_hexView);
        Controls.Add(_summary);
        Controls.Add(_actions);
        Controls.Add(_statusBar);

        ReloadCertificate();
    }

    private Button MakeAction(string text, EventHandler onClick)
    {
        Button button = new()
        {
            Text = text,
            AutoSize = true,
            Margin = new Padding(6, 3, 0, 3),
        };
        button.Click += onClick;
        return button;
    }

    private void ReloadCertificate()
    {
        try
        {
            _cert = _readCert();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _status.Text = $"Could not read the certificate: {e.Message}";
            return;
        }

        ShowSummary();
        _hexView.Text = FormatHexDump(_cert);
        _status.Text = $"Read {_cert.Length} bytes.";
    }

    private void ShowSummary()
    {
        _summary.Controls.Clear();

        AddRow("Card", _cardPath);
        Label state = AddRow("State", DescribeState(_cert, out bool usable));
        state.ForeColor = usable ? SystemColors.ControlText : Color.Firebrick;
        _tips.SetToolTip(state, $"The certificate area of the card: {XciContent.CertificateSize} bytes at offset 0x{XciContent.CertificateOffset:X}.");
        AddRow("Size", $"{_cert.Length} bytes at 0x{XciContent.CertificateOffset:X}");
        AddRow("SHA-256", Convert.ToHexString(SHA256.HashData(_cert)).ToLowerInvariant());
        // Names inside a real certificate are plain text, so they are worth
        // listing; an empty area has nothing to say here.
        string readable = FindText(_cert);
        if (readable.Length > 0)
        {
            Label text = AddRow("Readable text", readable);
            _tips.SetToolTip(text, "Issuer and subject names inside a certificate are stored as plain text.");
        }
    }


    private Label AddRow(string name, string value)
    {
        _summary.Controls.Add(new Label
        {
            Text = name + ':',
            AutoSize = true,
            Font = new Font(Font, FontStyle.Bold),
            Margin = new Padding(0, 2, 10, 2),
        });

        Label field = new()
        {
            Text = value,
            AutoSize = true,
            MaximumSize = new Size(470, 0),
            Margin = new Padding(0, 2, 0, 2),
        };
        _summary.Controls.Add(field);
        return field;
    }

    // What the certificate area holds; a card that was never certified and one
    // whose certificate was cleared look the same to the reader, so say so.
    private static string DescribeState(byte[] cert, out bool usable)
    {
        usable = false;
        if (cert.Length == 0)
        {
            return "nothing to read";
        }

        if (AllEqual(cert, 0xFF))
        {
            return "no certificate: every byte is 0xFF (a cleared area, or an image that never carried one)";
        }

        if (AllEqual(cert, 0x00))
        {
            return "no certificate: every byte is 0x00, the area was never written";
        }

        usable = true;
        int filled = CountEqual(cert, 0xFF);
        return filled > cert.Length / 2
            ? $"certificate data, {cert.Length - filled} of {cert.Length} bytes are not 0xFF"
            : $"certificate data, {cert.Length} bytes";
    }

    private static bool AllEqual(byte[] data, byte value) => CountEqual(data, value) == data.Length;

    private static int CountEqual(byte[] data, byte value)
    {
        int count = 0;
        foreach (byte b in data)
        {
            if (b == value) count++;
        }

        return count;
    }

    // Names and issuers are stored as plain text, so the readable fragments are
    // shown instead of forcing the user to pick them out of the dump.
    private static string FindText(byte[] data)
    {
        StringBuilder runs = new();
        int found = 0;
        StringBuilder current = new();
        for (int i = 0; i <= data.Length; i++)
        {
            bool printable = i < data.Length && data[i] is >= 0x20 and <= 0x7E;
            if (printable)
            {
                current.Append((char)data[i]);
                continue;
            }

            if (current.Length >= 4)
            {
                if (found == 4)
                {
                    runs.Append(" ...");
                    break;
                }

                runs.Append(runs.Length > 0 ? $"  \"{current}\"" : $"\"{current}\"");
                found++;
            }

            current.Clear();
        }

        return runs.ToString();
    }

    private static string FormatHexDump(byte[] data)
    {
        StringBuilder dump = new(data.Length * 4);
        for (int i = 0; i < data.Length; i += 16)
        {
            dump.Append($"{i:X8}:  ");
            for (int j = 0; j < 16; j++)
            {
                dump.Append(i + j < data.Length ? $"{data[i + j]:X2} " : "   ");
                if (j == 7) dump.Append(' ');
            }

            dump.Append("  ");
            for (int j = 0; j < 16 && i + j < data.Length; j++)
            {
                char c = (char)data[i + j];
                dump.Append(c < 0x20 || c >= 0x7F ? '.' : c);
            }

            dump.AppendLine();
        }

        return dump.ToString();
    }

    private void CopyHex(object? sender, EventArgs e)
    {
        try
        {
            Clipboard.SetText(Convert.ToHexString(_cert).ToLowerInvariant());
            _status.Text = $"Copied {_cert.Length * 2} hex characters to the clipboard.";
        }
        catch (Exception ex) when (ex is ExternalException or InvalidOperationException)
        {
            _status.Text = "The clipboard refused the copy, try again.";
        }
    }

    private void SaveCert(object? sender, EventArgs e)
    {
        SaveFileDialog dialog = new()
        {
            Filter = "gamecard_cert.dat (*.dat)|*.dat",
            FileName = "gamecard_cert.dat",
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        try
        {
            File.WriteAllBytes(dialog.FileName, _cert);
            _status.Text = $"Saved to {dialog.FileName}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _status.Text = $"Could not save: {ex.Message}";
        }
    }
}
