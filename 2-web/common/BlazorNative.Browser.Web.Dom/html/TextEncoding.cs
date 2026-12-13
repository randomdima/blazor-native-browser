using System.Text;
using BlazorNative.Browser.JavaScript;
using BlazorNative.Html;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>
/// The Encoding Standard's encodings for TextDecoder and FileReader (Encoding §4): found by label through Blazor Native's
/// table (<see cref="HtmlEncodings"/>) and decoded by .NET's encodings, with x-user-defined and the replacement encoding
/// written here. Where .NET's code pages differ from the standard's index tables the WPT encoding subset shows it.
/// </summary>
public sealed class TextEncodingEntry(string name, Func<bool, Encoding> make)
{
    public string Name { get; } = name;

    /// <summary>The decoder's encoding: errors as U+FFFD, or thrown with <paramref name="fatal"/>.</summary>
    public Encoding Create(bool fatal) => make(fatal);

    public bool IsUnicode => Name is "utf-8" or "utf-16le" or "utf-16be";
}

public static class TextEncodings
{
    public static readonly TextEncodingEntry Utf8 = new TextEncodingEntry("utf-8", fatal => new UTF8Encoding(false, throwOnInvalidBytes: fatal));

    private static readonly string[] ReplacementLabels = ["csiso2022kr", "hz-gb-2312", "iso-2022-cn", "iso-2022-cn-ext", "iso-2022-kr", "replacement"];

    /// <summary>"Get an encoding" (§4.2): the label trimmed of ASCII whitespace and matched case-insensitively; null for none.</summary>
    public static TextEncodingEntry Find(string label)
    {
        if (label == null)
            return null;
        string key = label.Trim(' ', '\t', '\n', '\f', '\r').ToLowerInvariant();
        if (ReplacementLabels.Contains(key))
            return new TextEncodingEntry("replacement", fatal => new ReplacementEncoding(fatal));
        if (HtmlEncodings.FromLabel(key) is not { } entry)
            return null;
        return entry.Name switch
        {
            "utf-8" => Utf8,
            "utf-16le" => new TextEncodingEntry("utf-16le", fatal => new UnicodeEncoding(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: fatal)),
            "utf-16be" => new TextEncodingEntry("utf-16be", fatal => new UnicodeEncoding(bigEndian: true, byteOrderMark: false, throwOnInvalidBytes: fatal)),
            "x-user-defined" => new TextEncodingEntry("x-user-defined", fatal => new UserDefinedEncoding()),
            string name => entry.Encoding == null ? null : new TextEncodingEntry(name, fatal => fatal ? Encoding.GetEncoding(entry.Encoding.CodePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback) : entry.Encoding),
        };
    }

    /// <summary>x-user-defined (§14.5): ASCII, and each byte from 0x80 as U+F780 plus its value less 0x80.</summary>
    private sealed class UserDefinedEncoding : Encoding
    {
        public override int GetByteCount(char[] chars, int index, int count) => count;
        public override int GetBytes(char[] chars, int charIndex, int charCount, byte[] bytes, int byteIndex)
        {
            for (int i = 0; i < charCount; i++)
                bytes[byteIndex + i] = (byte)(chars[charIndex + i] is >= '' and <= '' ? chars[charIndex + i] - 0xF700 : chars[charIndex + i]);
            return charCount;
        }

        public override int GetCharCount(byte[] bytes, int index, int count) => count;
        public override int GetChars(byte[] bytes, int byteIndex, int byteCount, char[] chars, int charIndex)
        {
            for (int i = 0; i < byteCount; i++)
                chars[charIndex + i] = bytes[byteIndex + i] < 0x80 ? (char)bytes[byteIndex + i] : (char)(0xF780 + bytes[byteIndex + i] - 0x80);
            return byteCount;
        }

        public override int GetMaxByteCount(int charCount) => charCount;
        public override int GetMaxCharCount(int byteCount) => byteCount;
    }

    /// <summary>The replacement encoding (§14.1): any non-empty input decodes to one U+FFFD (or an error when fatal).</summary>
    private sealed class ReplacementEncoding(bool fatal) : Encoding
    {
        public override int GetByteCount(char[] chars, int index, int count) => 0;
        public override int GetBytes(char[] chars, int charIndex, int charCount, byte[] bytes, int byteIndex) => 0;
        public override int GetCharCount(byte[] bytes, int index, int count) => count > 0 ? 1 : 0;

        public override int GetChars(byte[] bytes, int byteIndex, int byteCount, char[] chars, int charIndex)
        {
            if (byteCount == 0)
                return 0;
            if (fatal)
                throw new DecoderFallbackException("the replacement encoding");
            chars[charIndex] = '�';
            return 1;
        }

        public override int GetMaxByteCount(int charCount) => 0;
        public override int GetMaxCharCount(int byteCount) => 1;
    }
}

/// <summary>A <c>TextEncoder</c> (Encoding §8.3): UTF-8 only.</summary>
public sealed class TextEncoderNative : DomNative
{
}

public static class TextEncoderImpl
{
    public static TextEncoderNative Construct(DomRealm dom) => new TextEncoderNative();

    /// <summary>encode (§8.3): UTF-8, a lone surrogate as U+FFFD.</summary>
    public static TypedArrayObject encode(DomRealm dom, TextEncoderNative self, string input) => BodyImpl.Uint8Array(dom, Encoding.UTF8.GetBytes(input));

    /// <summary>encodeInto (§8.3): as many whole code points as fit; how many UTF-16 units were read and bytes written.</summary>
    public static Dict_TextEncoderEncodeIntoResult encodeInto(DomRealm dom, TextEncoderNative self, string source, TypedArrayObject destination)
    {
        Span<byte> target = destination.Bytes;
        int read = 0, written = 0;
        Span<byte> buffer = stackalloc byte[4];
        while (read < source.Length)
        {
            Rune rune = Rune.DecodeFromUtf16(source.AsSpan(read), out Rune r, out int used) == System.Buffers.OperationStatus.Done ? r : Rune.ReplacementChar;
            int n = rune.EncodeToUtf8(buffer);
            if (written + n > target.Length)
                break;
            buffer[..n].CopyTo(target[written..]);
            written += n;
            read += Math.Max(used, 1);
        }
        return new Dict_TextEncoderEncodeIntoResult { Read = (ulong)read, Written = (ulong)written };
    }
}

public static class TextEncoderCommonImpl
{
    public static string get_encoding(DomRealm dom, TextEncoderNative self) => "utf-8";
}

/// <summary>A <c>TextDecoder</c> (Encoding §8.2): its encoding, its error mode and BOM handling, and a decoder kept across streamed calls.</summary>
public sealed class TextDecoderNative : DomNative
{
    public TextEncodingEntry Entry;
    public bool Fatal, IgnoreBom;
    public Decoder Decoder;

    /// <summary>Whether the stream's start has been seen (its BOM, if any, already dropped).</summary>
    public bool Started;
}

public static class TextDecoderImpl
{
    public static TextDecoderNative Construct(DomRealm dom, string label, Dict_TextDecoderOptions options)
    {
        TextEncodingEntry entry = TextEncodings.Find(label);
        if (entry == null || entry.Name == "replacement")
            throw JsException.RangeError($"Failed to construct 'TextDecoder': The encoding label provided ('{label}') is invalid.");
        return new TextDecoderNative { Entry = entry, Fatal = options.Fatal, IgnoreBom = options.IgnoreBOM };
    }

    /// <summary>decode (§8.2.3): the bytes through the stream's decoder; a BOM of the decoder's own encoding dropped at the stream's start.</summary>
    public static string decode(DomRealm dom, TextDecoderNative self, JsObject input, Dict_TextDecodeOptions options)
    {
        self.Decoder ??= self.Entry.Create(self.Fatal).GetDecoder();
        byte[] bytes = input == null ? [] : Idl.CopyOf(input);
        string text;
        try
        {
            char[] chars = new char[self.Decoder.GetCharCount(bytes, 0, bytes.Length, flush: !options.Stream) + 1];
            int n = self.Decoder.GetChars(bytes, 0, bytes.Length, chars, 0, flush: !options.Stream);
            text = new string(chars, 0, n);
        }
        catch (DecoderFallbackException)
        {
            (self.Started, self.Decoder) = (false, null);
            throw JsException.TypeError("Failed to execute 'decode' on 'TextDecoder': The encoded data was not valid.");
        }
        if (!self.Started && text.Length > 0)
        {
            if (!self.IgnoreBom && self.Entry.IsUnicode && text[0] == '﻿')
                text = text[1..];
            self.Started = true;
        }
        if (!options.Stream)
            (self.Started, self.Decoder) = (false, null);
        return text;
    }

    /// <summary>Whole bytes decoded as FileReader's readAsText does: a BOM chooses UTF-8 or UTF-16 and is dropped, errors as U+FFFD.</summary>
    internal static string DecodeAll(byte[] bytes, TextEncodingEntry entry)
    {
        if (bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
            return TextEncodings.Utf8.Create(false).GetString(bytes, 3, bytes.Length - 3);
        if (bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]))
            return new UnicodeEncoding(false, false).GetString(bytes, 2, bytes.Length - 2);
        if (bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]))
            return new UnicodeEncoding(true, false).GetString(bytes, 2, bytes.Length - 2);
        return entry.Create(false).GetString(bytes);
    }
}

public static class TextDecoderCommonImpl
{
    public static string get_encoding(DomRealm dom, TextDecoderNative self) => self.Entry.Name;
    public static bool get_fatal(DomRealm dom, TextDecoderNative self) => self.Fatal;
    public static bool get_ignoreBOM(DomRealm dom, TextDecoderNative self) => self.IgnoreBom;
}
