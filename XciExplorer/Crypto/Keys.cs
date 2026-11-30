using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace XciExplorer.Crypto;

public static class Keys
{
    // Keys are never bundled with the application. The user must place
    // prod.keys (and optionally title.keys) in the root of the executable.
    // title.keys is only required for titlekey-encrypted NCA sections.
    private static readonly Lazy<KeySet> _table = new(LoadTable);

    public static KeySet Table => _table.Value;

    public static void EnsureLoaded() => _ = Table;

    public static string? HeaderKey
    {
        get
        {
            if (Table.Keyset.TryGetValue("header_key", out var value)) return value.Replace(" ", "");
            return null;
        }
    }

    public static byte[]? MasterKey(int index)
    {
        if (Table.Keyset.TryGetValue($"master_key_{index:X2}", out var value)) return ParseHex(value);
        return null;
    }

    public static byte[]? TitleKey(ReadOnlySpan<byte> rightsId, int cryptoType)
    {
        var sb = new StringBuilder(rightsId.Length * 2);
        foreach (byte b in rightsId) sb.Append(b.ToString("x2"));
        if (!Table.TitleKeys.TryGetValue(sb.ToString(), out var value)) return null;

        byte[]? encrypted = ParseHex(value);
        if (encrypted == null || encrypted.Length < 16) return null;

        // Title keys are stored encrypted with the title key encryption key.
        byte[]? kek = TitleKek(cryptoType);
        if (kek == null) return null;
        return AesEcb.DecryptBlock(kek, encrypted.AsSpan(0, 16).ToArray());
    }

    // Title key encryption key for a master key revision. Uses the explicit
    // titlekek_XX entry when present, otherwise derives it from the master key.
    public static byte[]? TitleKek(int cryptoType)
    {
        if (Table.Keyset.TryGetValue($"titlekek_{cryptoType:X2}", out var direct))
        {
            byte[]? parsed = ParseHex(direct);
            if (parsed != null && parsed.Length == 16) return parsed;
        }

        string? sourceHex = GetRaw("titlekek_source");
        byte[]? master = MasterKey(cryptoType);
        if (sourceHex == null || master == null) return null;
        byte[]? source = ParseHex(sourceHex);
        if (source == null || source.Length < 16) return null;
        return AesEcb.DecryptBlock(master, source.AsSpan(0, 16).ToArray());
    }

    // Key area encryption key for cryptoType group (0..2) and kaek index (0=application,1=ocean,2=system).
    // Prefers an explicit key_area_key_*_## entry, otherwise derives it from the *_source seeds.
    public static byte[]? KeyAreaKey(int cryptoType, int kaekIndex)
    {
        string? sourceName = kaekIndex switch
        {
            0 => "key_area_key_application_source",
            1 => "key_area_key_ocean_source",
            2 => "key_area_key_system_source",
            _ => null
        };
        string? keyName = sourceName is null ? null : sourceName.Replace("_source", $"_{cryptoType:X2}");

        if (keyName is not null && Table.Keyset.TryGetValue(keyName, out var direct))
        {
            return ParseHex(direct);
        }

        if (sourceName is null || !Table.Keyset.TryGetValue(sourceName, out var sourceHex)) return null;
        var master = MasterKey(cryptoType);
        if (master is null) return null;
        var source = ParseHex(sourceHex);
        if (source is null || source.All(b => b == 0)) return null;

        var kekGeneration = ParseHex(GetRaw("aes_kek_generation_source"));
        var keyGeneration = ParseHex(GetRaw("aes_key_generation_source"));
        if (kekGeneration is null) return null;

        byte[] kek = AesEcb.DecryptBlock(master, kekGeneration);
        byte[] srcKek = AesEcb.DecryptBlock(kek, source);
        if (keyGeneration is null || keyGeneration.All(b => b == 0)) return srcKek;
        return AesEcb.DecryptBlock(srcKek, keyGeneration);
    }

    private static string? GetRaw(string name) => Table.Keyset.TryGetValue(name, out var v) ? v : null;

    private static KeySet LoadTable()
    {
        var keyset = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var titleKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // Keys must be supplied by the user in the root of the executable.
        // prod.keys holds the console keys; title.keys (optional) holds the
        // per-rights-id title keys and overrides entries with the same name.
        string[] roots = { AppContext.BaseDirectory, Environment.CurrentDirectory };
        string[] names = { "prod.keys", "title.keys" };

        foreach (string root in roots)
        {
            if (string.IsNullOrEmpty(root)) continue;
            foreach (string name in names)
            {
                string file = Path.Combine(root, name);
                if (!File.Exists(file)) continue;
                try
                {
                    string text = File.ReadAllText(file);
                    ParseKeyText(text, keyset, titleKeys);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        return new KeySet(keyset, titleKeys);
    }

    private static void ParseKeyText(string text, Dictionary<string, string> keyset, Dictionary<string, string> titleKeys)
    {
        foreach (string rawLine in text.Split('\n'))
        {
            string trimmed = rawLine.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#')) continue;
            int eq = trimmed.IndexOf('=');
            if (eq < 0) continue;
            string name = trimmed[..eq].Trim().ToLowerInvariant();
            if (name.Length == 0) continue;
            string value = trimmed[(eq + 1)..].Trim();
            // title.keys format: 32-hex rights_id = 32-hex titlekey
            if (name.Length == 32 && IsHex(name.AsSpan()) && value.Length >= 32 && IsHex(value.AsSpan(0, 32)))
            {
                titleKeys[name] = value.AsSpan(0, 32).ToString();
            }
            else
            {
                keyset[name] = value;
            }
        }
    }

    private static bool IsHex(ReadOnlySpan<char> s)
    {
        if (s.IsEmpty) return false;
        foreach (char c in s)
        {
            if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F'))) return false;
        }
        return true;
    }

    public static byte[]? ParseHex(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return null;
        string h = hex.Replace(" ", "");
        if (h.Length % 2 != 0) return null;
        byte[] bytes = new byte[h.Length / 2];
        for (int i = 0; i < bytes.Length; i++)
        {
            if (!int.TryParse(h.AsSpan(i * 2, 2), System.Globalization.NumberStyles.HexNumber, null, out int v)) return null;
            bytes[i] = (byte)v;
        }
        return bytes;
    }
}

public sealed class KeySet
{
    public Dictionary<string, string> Keyset { get; }
    public Dictionary<string, string> TitleKeys { get; }

    public KeySet(Dictionary<string, string> keyset, Dictionary<string, string> titleKeys)
    {
        Keyset = keyset;
        TitleKeys = titleKeys;
    }
}
