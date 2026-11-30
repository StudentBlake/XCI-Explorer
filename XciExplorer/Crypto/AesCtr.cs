using System;

namespace XciExplorer.Crypto;

/// <summary>
/// AES-CTR as used by hactool for NCA sections.
/// The 128-bit counter is built like hactool's nca_init/nca_update_ctr:
///   bytes 0-7  = section_ctr[7..0] (reversed, from the NCA section header)
///   bytes 8-15 = section_start_offset >> 4, most significant byte first
/// The counter is incremented as a big-endian 128-bit integer (the least
/// significant byte is byte 15), matching mbedtls' CTR mode.
/// </summary>
public sealed class AesCtr
{
    private readonly byte[] _key;
    private readonly byte[] _counter = new byte[16];
    private byte[] _keystream = Array.Empty<byte>();
    private int _keystreamPos;

    public AesCtr(byte[] key) => _key = key;

    /// <param name="sectionCtr">8-byte section CTR from the NCA section header.</param>
    /// <param name="sectionStartOffset">Byte offset of the section within the NCA image.</param>
    public void SetCounter(byte[] sectionCtr, long sectionStartOffset)
    {
        if (sectionCtr.Length < 8) throw new ArgumentException("sectionCtr must be at least 8 bytes", nameof(sectionCtr));

        // bytes 0-7 = section_ctr reversed
        for (int i = 0; i < 8; i++)
            _counter[i] = sectionCtr[7 - i];

        // bytes 8-15 = sectionStartOffset >> 4, most significant byte first
        ulong position = (ulong)(sectionStartOffset >> 4);
        for (int i = 0; i < 8; i++)
            _counter[8 + i] = (byte)(position >> ((7 - i) * 8));

        _keystream = Array.Empty<byte>();
        _keystreamPos = 0;
    }

    /// <summary>
    /// Sets the counter from a prefix that is used verbatim (the NSZ section
    /// format stores the already assembled prefix instead of the raw NCA
    /// section counter, which hactool reverses).
    /// </summary>
    /// <param name="counterPrefix">8-byte counter prefix.</param>
    /// <param name="offset">Byte offset of the data within the NCA image.</param>
    public void SetCounterRaw(ReadOnlySpan<byte> counterPrefix, long offset)
    {
        if (counterPrefix.Length < 8) throw new ArgumentException("counterPrefix must be at least 8 bytes", nameof(counterPrefix));

        counterPrefix[..8].CopyTo(_counter);

        ulong position = (ulong)(offset >> 4);
        for (int i = 0; i < 8; i++)
            _counter[8 + i] = (byte)(position >> ((7 - i) * 8));

        // The data may start inside an AES block; skip the bytes before it.
        _keystream = AesEcb.EncryptBlock(_key, _counter);
        _keystreamPos = (int)(offset & 0xF);
        IncrementCounter();
    }

    public void Crypt(byte[] data, int offset, int count)
    {
        int processed = 0;
        while (processed < count)
        {
            if (_keystreamPos == _keystream.Length)
            {
                _keystream = AesEcb.EncryptBlock(_key, _counter);
                _keystreamPos = 0;
                IncrementCounter();
            }

            int take = Math.Min(_keystream.Length - _keystreamPos, count - processed);
            for (int i = 0; i < take; i++)
            {
                data[offset + processed + i] ^= _keystream[_keystreamPos + i];
            }

            processed += take;
            _keystreamPos += take;
        }
    }

    // Increment the counter as a big-endian 128-bit integer.
    private void IncrementCounter()
    {
        for (int i = 15; i >= 0; i--)
        {
            if (++_counter[i] != 0) break;
        }
    }
}
