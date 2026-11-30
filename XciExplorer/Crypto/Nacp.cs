using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace XciExplorer.Crypto;

/// <summary>
/// NACP (Nintendo Application Control Properties) metadata, stored in the
/// control NCA as "control.nacp". It holds one language entry per supported
/// language plus the display data with the version and the product code.
/// </summary>
public sealed class Nacp
{
    public const int LanguageCount = 16;
    public const int LanguageEntrySize = 0x300;
    public const int DisplayDataOffset = 0x3000;
    public const int DisplayDataSize = 0x1000;

    public sealed class Language
    {
        /// <summary>Game title in this language.</summary>
        public string Title { get; init; } = "";

        /// <summary>Game author (publisher) in this language.</summary>
        public string Author { get; init; } = "";

        public bool IsPresent => Title.Length > 0;
    }

    public IReadOnlyList<Language> Languages { get; }

    /// <summary>Application version, for example "1.0.0".</summary>
    public string Version { get; }

    /// <summary>Product code, for example "AS8SA". Empty when the game has none.</summary>
    public string ProductCode { get; }

    private Nacp(IReadOnlyList<Language> languages, string version, string productCode)
    {
        Languages = languages;
        Version = version;
        ProductCode = productCode;
    }

    public static Nacp Parse(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Length < DisplayDataOffset + DisplayDataSize)
            throw new InvalidDataException("NACP data is too small.");

        // The language entries either start with the title directly or are
        // prefixed by a checksum and hold UTF-16 strings.
        bool utf16 = data[1] == 0 && data[2] != 0;
        int titleOffset = utf16 ? 4 : 0;
        int authorOffset = utf16 ? 0x204 : 0x200;

        var languages = new List<Language>(LanguageCount);
        for (int i = 0; i < LanguageCount; i++)
        {
            int entryOffset = i * LanguageEntrySize;
            if (entryOffset + LanguageEntrySize > data.Length) break;

            languages.Add(new Language
            {
                Title = ReadString(data, entryOffset + titleOffset, 0x200, utf16),
                Author = ReadString(data, entryOffset + authorOffset, 0x100, utf16)
            });
        }

        int display = DisplayDataOffset;
        string version = ReadString(data, display + 0x60, 16, false);
        string productCode = ReadString(data, display + 0xA8, 8, false);

        return new Nacp(languages, version, productCode);
    }

    private static string ReadString(byte[] data, int offset, int length, bool utf16)
    {
        if (offset < 0 || offset + length > data.Length) return "";

        int step = utf16 ? 2 : 1;
        int end = offset;
        while (end + step <= offset + length)
        {
            if (data[end] == 0 && (!utf16 || data[end + 1] == 0)) break;
            end += step;
        }

        string value = utf16
            ? Encoding.Unicode.GetString(data, offset, end - offset)
            : Encoding.UTF8.GetString(data, offset, end - offset);

        return value.TrimEnd('\0').Trim();
    }
}
