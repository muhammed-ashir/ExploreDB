using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace ExploreDB.Services;

public sealed record BinaryStructuredTextPreview(
    string Format,
    string Language,
    string FileExtension,
    string Content,
    bool WasCompressed
);

public static class BinaryDataHelper
{
    public const int ShortBinaryThreshold = 64;
    public const int MaxTextPreviewBytes = 2 * 1024 * 1024;

    /// <summary>
    /// Checks if a byte array has the magic bytes of a known image format (PNG, JPEG, GIF, BMP, WEBP, ICO, TIFF, SVG).
    /// </summary>
    public static bool IsImage(byte[]? bytes, out string format, out string mimeType)
    {
        format = string.Empty;
        mimeType = string.Empty;

        if (bytes == null || bytes.Length < 3)
            return false;

        // PNG: 89 50 4E 47 0D 0A 1A 0A
        if (bytes.Length >= 8 &&
            bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47 &&
            bytes[4] == 0x0D && bytes[5] == 0x0A && bytes[6] == 0x1A && bytes[7] == 0x0A)
        {
            format = "PNG";
            mimeType = "image/png";
            return true;
        }

        // JPEG / JPG: FF D8 FF
        if (bytes.Length >= 3 &&
            bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
        {
            format = "JPEG";
            mimeType = "image/jpeg";
            return true;
        }

        // GIF: GIF87a or GIF89a (47 49 46 38)
        if (bytes.Length >= 6 &&
            bytes[0] == 0x47 && bytes[1] == 0x49 && bytes[2] == 0x46 && bytes[3] == 0x38 &&
            (bytes[4] == 0x37 || bytes[4] == 0x39) && bytes[5] == 0x61)
        {
            format = "GIF";
            mimeType = "image/gif";
            return true;
        }

        // BMP: 42 4D ("BM")
        if (bytes.Length >= 2 &&
            bytes[0] == 0x42 && bytes[1] == 0x4D)
        {
            format = "BMP";
            mimeType = "image/bmp";
            return true;
        }

        // WebP: RIFF....WEBP (52 49 46 46 .... 57 45 42 50)
        if (bytes.Length >= 12 &&
            bytes[0] == 0x52 && bytes[1] == 0x49 && bytes[2] == 0x46 && bytes[3] == 0x46 &&
            bytes[8] == 0x57 && bytes[9] == 0x45 && bytes[10] == 0x42 && bytes[11] == 0x50)
        {
            format = "WEBP";
            mimeType = "image/webp";
            return true;
        }

        // ICO: 00 00 01 00
        if (bytes.Length >= 4 &&
            bytes[0] == 0x00 && bytes[1] == 0x00 && bytes[2] == 0x01 && bytes[3] == 0x00)
        {
            format = "ICO";
            mimeType = "image/x-icon";
            return true;
        }

        // CUR: Windows Cursor (00 00 02 00 + valid ICONDIR directory & DIB/PNG payload)
        if (IsValidCur(bytes))
        {
            format = "CUR";
            mimeType = "image/x-icon";
            return true;
        }

        // TIFF: 49 49 2A 00 (little endian) or 4D 4D 00 2A (big endian)
        if (bytes.Length >= 4 &&
            ((bytes[0] == 0x49 && bytes[1] == 0x49 && bytes[2] == 0x2A && bytes[3] == 0x00) ||
             (bytes[0] == 0x4D && bytes[1] == 0x4D && bytes[2] == 0x00 && bytes[3] == 0x2A)))
        {
            format = "TIFF";
            mimeType = "image/tiff";
            return true;
        }

        // SVG: XML text with <svg
        if (bytes.Length >= 5)
        {
            try
            {
                int checkLen = Math.Min(bytes.Length, 512);
                string text = Encoding.UTF8.GetString(bytes, 0, checkLen).TrimStart();
                if (text.StartsWith("<svg", StringComparison.OrdinalIgnoreCase) ||
                    (text.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase) && text.Contains("<svg", StringComparison.OrdinalIgnoreCase)))
                {
                    format = "SVG";
                    mimeType = "image/svg+xml";
                    return true;
                }
            }
            catch { }
        }

        return false;
    }

    /// <summary>
    /// Checks if a byte array starts with the %PDF magic header.
    /// </summary>
    public static bool IsPdf(byte[]? bytes)
    {
        return bytes != null && bytes.Length >= 4 &&
               bytes[0] == 0x25 && bytes[1] == 0x50 && bytes[2] == 0x44 && bytes[3] == 0x46;
    }

    /// <summary>
    /// Converts bytes to a human-readable file size (e.g. 1.2 KB, 45.6 MB).
    /// </summary>
    public static string FormatFileSize(long bytes)
    {
        if (bytes < 1024)
            return $"{bytes} B";
        if (bytes < 1024 * 1024)
            return $"{(bytes / 1024.0):F1} KB";
        return $"{(bytes / (1024.0 * 1024.0)):F2} MB";
    }

    /// <summary>
    /// Formats a byte array as an uppercase hexadecimal string with an optional 0x prefix.
    /// </summary>
    public static string ToHexString(byte[]? bytes, bool prefix = true)
    {
        if (bytes == null || bytes.Length == 0) return prefix ? "0x" : string.Empty;
        var hex = Convert.ToHexString(bytes);
        return prefix ? "0x" + hex : hex;
    }

    /// <summary>
    /// Formats binary data for general string/display representations.
    /// </summary>
    public static string FormatBinaryForDisplay(byte[]? bytes)
    {
        if (bytes == null) return "NULL";
        if (bytes.Length <= ShortBinaryThreshold)
        {
            return ToHexString(bytes, prefix: true);
        }
        if (IsImage(bytes, out var format, out _))
        {
            return $"[Image: {format}, {FormatFileSize(bytes.Length)}]";
        }
        if (IsPdf(bytes))
        {
            return $"[PDF: {FormatFileSize(bytes.Length)}]";
        }
        return $"[Binary: {FormatFileSize(bytes.Length)}]";
    }

    /// <summary>
    /// Gets the raw 0x hexadecimal string representation for display in text boxes (with truncation for extreme sizes).
    /// </summary>
    public static string GetRawHexForDisplay(byte[]? bytes, int maxChars = 65536)
    {
        if (bytes == null || bytes.Length == 0) return "0x";
        var hex = Convert.ToHexString(bytes);
        if (hex.Length <= maxChars)
        {
            return "0x" + hex;
        }
        return "0x" + hex.Substring(0, maxChars) + $"\r\n\r\n... [Display truncated: Showing first {maxChars:N0} of {hex.Length:N0} characters. Click 'Copy Hex' to copy the complete data.]";
    }

    /// <summary>
    /// Generates a classic formatted hex dump with Offset, Hex bytes, and ASCII representation.
    /// </summary>
    public static string GenerateHexDump(byte[]? bytes, int maxBytes = 8192)
    {
        if (bytes == null || bytes.Length == 0) return "(empty binary data)";

        var sb = new StringBuilder();
        int length = Math.Min(bytes.Length, maxBytes);

        sb.AppendLine("Offset    00 01 02 03 04 05 06 07  08 09 0A 0B 0C 0D 0E 0F   ASCII");
        sb.AppendLine("--------  -----------------------------------------------   ----------------");

        for (int i = 0; i < length; i += 16)
        {
            sb.Append(i.ToString("X8"));
            sb.Append("  ");

            // Hex representation
            for (int j = 0; j < 16; j++)
            {
                if (i + j < length)
                {
                    sb.Append(bytes[i + j].ToString("X2"));
                    sb.Append(j == 7 ? "  " : " ");
                }
                else
                {
                    sb.Append("  ");
                    sb.Append(j == 7 ? "  " : " ");
                }
            }

            sb.Append(" ");

            // ASCII representation
            for (int j = 0; j < 16 && (i + j) < length; j++)
            {
                byte b = bytes[i + j];
                // Printable ASCII
                if (b >= 32 && b <= 126)
                    sb.Append((char)b);
                else
                    sb.Append('.');
            }

            sb.AppendLine();
        }

        if (bytes.Length > maxBytes)
        {
            sb.AppendLine();
            sb.AppendLine($"... [Display truncated: Showing first {FormatFileSize(maxBytes)} of {FormatFileSize(bytes.Length)}. Use Download or Copy Hex for complete data.]");
        }

        return sb.ToString();
    }

    /// <summary>
    /// Validates Windows Cursor (.CUR) structure (00 00 02 00 header, directory bounds, and DIB/PNG payload).
    /// </summary>
    private static bool IsValidCur(byte[] bytes)
    {
        if (bytes.Length < 22 ||
            bytes[0] != 0x00 || bytes[1] != 0x00 || bytes[2] != 0x02 || bytes[3] != 0x00)
        {
            return false;
        }

        int count = bytes[4] | (bytes[5] << 8);
        if (count < 1 || count > 64)
            return false;

        int headerSize = 6 + (count * 16);
        if (bytes.Length < headerSize)
            return false;

        // Validate first directory entry (reserved byte == 0, valid offset & size, DIB/PNG payload)
        if (bytes[9] != 0x00)
            return false;

        uint imageSize = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(14, 4));
        uint imageOffset = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(18, 4));
        if (imageSize < 16 || imageOffset < (uint)headerSize || (long)imageOffset + imageSize > bytes.Length)
            return false;

        int offset = (int)imageOffset;
        if (IsPngSignature(bytes, offset))
            return true;

        if (offset + 16 > bytes.Length)
            return false;

        uint dibHeaderSize = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset, 4));
        return dibHeaderSize is 40 or 12 or 108 or 124;
    }

    private static bool IsPngSignature(byte[] bytes, int offset)
    {
        return offset + 8 <= bytes.Length &&
               bytes[offset] == 0x89 && bytes[offset + 1] == 0x50 &&
               bytes[offset + 2] == 0x4E && bytes[offset + 3] == 0x47 &&
               bytes[offset + 4] == 0x0D && bytes[offset + 5] == 0x0A &&
               bytes[offset + 6] == 0x1A && bytes[offset + 7] == 0x0A;
    }

    /// <summary>
    /// Converts .CUR bytes into an in-memory .ICO copy so Chromium &lt;img&gt; tags render cursor images
    /// while leaving raw bytes intact for Save File, Copy Hex, and Raw Hex display.
    /// </summary>
    public static byte[] GetImagePreviewBytes(byte[] bytes, string format)
    {
        if (!string.Equals(format, "CUR", StringComparison.OrdinalIgnoreCase) || !IsValidCur(bytes))
            return bytes;

        var ico = (byte[])bytes.Clone();
        ico[2] = 0x01; // Resource type 1 = ICO

        int count = ico[4] | (ico[5] << 8);
        int headerSize = 6 + (count * 16);
        for (int k = 0; k < count; k++)
        {
            int entryOffset = 6 + (k * 16);
            if (entryOffset + 16 > ico.Length) break;

            uint imageSize = BinaryPrimitives.ReadUInt32LittleEndian(ico.AsSpan(entryOffset + 8, 4));
            uint imageOffset = BinaryPrimitives.ReadUInt32LittleEndian(ico.AsSpan(entryOffset + 12, 4));
            if (imageOffset < (uint)headerSize || (long)imageOffset + imageSize > ico.Length)
                continue;

            int offset = (int)imageOffset;
            if (!IsPngSignature(ico, offset) && offset + 16 <= ico.Length &&
                BinaryPrimitives.ReadUInt32LittleEndian(ico.AsSpan(offset, 4)) >= 40)
            {
                ico[entryOffset + 4] = ico[offset + 12]; // biPlanes low
                ico[entryOffset + 5] = ico[offset + 13]; // biPlanes high
                ico[entryOffset + 6] = ico[offset + 14]; // biBitCount low
                ico[entryOffset + 7] = ico[offset + 15]; // biBitCount high
            }
            else
            {
                ico[entryOffset + 4] = 0x01;
                ico[entryOffset + 5] = 0x00;
                ico[entryOffset + 6] = 0x00;
                ico[entryOffset + 7] = 0x00;
            }
        }

        return ico;
    }

    /// <summary>
    /// Attempts on-demand decoding and strict validation of binary bytes (UTF-8, UTF-16 LE/BE, or GZip-wrapped)
    /// into formatted JSON or XML for previewing in the binary modal.
    /// </summary>
    public static bool TryExtractStructuredText(byte[]? bytes, out BinaryStructuredTextPreview? preview)
    {
        preview = null;
        if (bytes == null || bytes.Length < 2 || bytes.Length > MaxTextPreviewBytes)
            return false;

        bool wasCompressed = false;
        byte[] payload = bytes;

        if (bytes.Length >= 10 && bytes[0] == 0x1F && bytes[1] == 0x8B && bytes[2] == 0x08)
        {
            if (!TryDecompressGZip(bytes, MaxTextPreviewBytes, out var decompressed))
                return false;
            wasCompressed = true;
            payload = decompressed;
        }

        if (!TryDecodeCandidateText(payload, out var rawText))
            return false;

        string trimmed = rawText.TrimEnd('\0').Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.IndexOf('\0') >= 0)
            return false;

        if ((trimmed[0] == '{' || trimmed[0] == '[') && TryFormatJson(trimmed, out var formattedJson))
        {
            preview = new BinaryStructuredTextPreview("JSON", "json", "json", formattedJson, wasCompressed);
            return true;
        }

        if (trimmed[0] == '<' && TryFormatXml(trimmed, out var formattedXml))
        {
            preview = new BinaryStructuredTextPreview("XML", "xml", "xml", formattedXml, wasCompressed);
            return true;
        }

        return false;
    }

    private static bool TryDecompressGZip(byte[] compressed, int maxOutputBytes, out byte[] decompressed)
    {
        decompressed = Array.Empty<byte>();
        try
        {
            using var input = new MemoryStream(compressed);
            using var gzip = new GZipStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            var buffer = new byte[8192];
            int total = 0;
            int read;
            while ((read = gzip.Read(buffer, 0, buffer.Length)) > 0)
            {
                total += read;
                if (total > maxOutputBytes)
                    return false;
                output.Write(buffer, 0, read);
            }
            decompressed = output.ToArray();
            return decompressed.Length >= 2;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryDecodeCandidateText(byte[] bytes, out string text)
    {
        text = string.Empty;
        if (bytes.Length < 2)
            return false;

        // 1. Check explicit BOM headers
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return TryDecodeStrict(bytes.AsSpan(3), new UTF8Encoding(false, true), out text);
        }
        if (bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            return TryDecodeStrict(bytes.AsSpan(2), new UnicodeEncoding(false, false, true), out text);
        }
        if (bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            return TryDecodeStrict(bytes.AsSpan(2), new UnicodeEncoding(true, false, true), out text);
        }

        // 2. Heuristic without BOM (check UTF-16 LE / BE first if even byte length & zero high/low bytes match JSON/XML)
        if ((bytes.Length & 1) == 0)
        {
            if (HasUtf16JsonOrXmlStart(bytes, bigEndian: false))
            {
                return TryDecodeStrict(bytes, new UnicodeEncoding(false, false, true), out text);
            }
            if (HasUtf16JsonOrXmlStart(bytes, bigEndian: true))
            {
                return TryDecodeStrict(bytes, new UnicodeEncoding(true, false, true), out text);
            }
        }

        // 3. UTF-8 (fast prefix gate before full decode)
        if (HasUtf8JsonOrXmlStart(bytes))
        {
            return TryDecodeStrict(bytes, new UTF8Encoding(false, true), out text);
        }

        return false;
    }

    private static bool TryDecodeStrict(ReadOnlySpan<byte> span, Encoding encoding, out string text)
    {
        text = string.Empty;
        try
        {
            text = encoding.GetString(span);
            return !string.IsNullOrWhiteSpace(text);
        }
        catch
        {
            return false;
        }
    }

    private static bool HasUtf8JsonOrXmlStart(byte[] bytes)
    {
        int i = 0;
        int limit = Math.Min(bytes.Length, 256);
        while (i < limit && (bytes[i] is 0x20 or 0x09 or 0x0D or 0x0A))
        {
            i++;
        }
        return i < bytes.Length && bytes[i] is (byte)'{' or (byte)'[' or (byte)'<';
    }

    private static bool HasUtf16JsonOrXmlStart(byte[] bytes, bool bigEndian)
    {
        int i = 0;
        int limit = Math.Min(bytes.Length - 1, 512);
        while (i + 1 < limit)
        {
            byte lo = bigEndian ? bytes[i + 1] : bytes[i];
            byte hi = bigEndian ? bytes[i] : bytes[i + 1];
            if (hi == 0x00 && (lo is 0x20 or 0x09 or 0x0D or 0x0A))
            {
                i += 2;
                continue;
            }
            return hi == 0x00 && (lo is (byte)'{' or (byte)'[' or (byte)'<');
        }
        return false;
    }

    private static bool TryFormatJson(string input, out string formatted)
    {
        formatted = string.Empty;
        try
        {
            using var doc = JsonDocument.Parse(input, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Disallow,
                AllowTrailingCommas = false
            });
            using var ms = new MemoryStream();
            using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions
            {
                Indented = true,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            }))
            {
                doc.WriteTo(writer);
            }
            formatted = Encoding.UTF8.GetString(ms.ToArray());
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryFormatXml(string input, out string formatted)
    {
        formatted = string.Empty;
        try
        {
            var readerSettings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = MaxTextPreviewBytes
            };
            using var sr = new StringReader(input);
            using var xr = XmlReader.Create(sr, readerSettings);
            var doc = XDocument.Load(xr, LoadOptions.None);

            using var ms = new MemoryStream();
            var writerSettings = new XmlWriterSettings
            {
                Indent = true,
                Encoding = new UTF8Encoding(false),
                OmitXmlDeclaration = doc.Declaration == null
            };
            using (var xw = XmlWriter.Create(ms, writerSettings))
            {
                doc.Save(xw);
            }
            formatted = Encoding.UTF8.GetString(ms.ToArray());
            return true;
        }
        catch
        {
            return false;
        }
    }
}
