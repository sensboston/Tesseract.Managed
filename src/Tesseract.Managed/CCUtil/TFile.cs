// Port of TFile from ccutil/serialis.h and ccutil/serialis.cpp, Tesseract 5.5.5.
// Not ported: Serialize, OpenWrite, CloseWrite, FWrite, SaveDataToFile and FileWriter are
// write-only paths and are not called by LSTM model loading. FILE* Open is unnecessary in
// managed code; LoadArchiveFile is a libarchive-only tessdata path and is not used for OCR.

using System;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Tesseract.CCUtil;

/// <summary>Reads Tesseract's serialized data from a memory buffer or file.</summary>
internal sealed class TFile
{
    // Model input is capped at 512 MiB; vector lengths are capped at ten million elements
    // and additionally must fit in the remaining serialized bytes before allocation.
    internal const int MaximumFileBytes = 512 * 1024 * 1024;
    internal const uint MaximumVectorElements = 10_000_000;

    private ReadOnlyMemory<byte> data;
    private int offset;
    private bool swap;

    /// <summary>RemainingBytes from ccutil/serialis.h.</summary>
    internal int RemainingBytes => data.Length - offset;

    /// <summary>Open(const char*, size_t) from ccutil/serialis.cpp.</summary>
    internal bool Open(byte[] bytes)
    {
        return bytes != null && Open((ReadOnlyMemory<byte>)bytes);
    }

    /// <summary>Open(const char*, size_t) from ccutil/serialis.cpp.</summary>
    internal bool Open(ReadOnlyMemory<byte> bytes)
    {
        if (bytes.Length > MaximumFileBytes)
        {
            Reset();
            return false;
        }

        try
        {
            data = bytes.ToArray();
        }
        catch (OutOfMemoryException)
        {
            Reset();
            return false;
        }

        offset = 0;
        swap = false;
        return true;
    }

    /// <summary>Open(const char*, FileReader) from ccutil/serialis.cpp.</summary>
    internal bool Open(string fileName)
    {
        try
        {
            var info = new FileInfo(fileName);
            if (!info.Exists || info.Length <= 0 || info.Length > MaximumFileBytes)
            {
                Reset();
                return false;
            }

            var bytes = File.ReadAllBytes(fileName);
            return Open(bytes);
        }
        catch (IOException)
        {
            Reset();
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            Reset();
            return false;
        }
        catch (ArgumentException)
        {
            Reset();
            return false;
        }
        catch (OutOfMemoryException)
        {
            Reset();
            return false;
        }
    }

    /// <summary>set_swap from ccutil/serialis.h.</summary>
    internal void SetSwap(bool value)
    {
        swap = value;
    }

    /// <summary>Rewind from ccutil/serialis.cpp.</summary>
    internal void Rewind()
    {
        offset = 0;
    }

    /// <summary>FRead from ccutil/serialis.cpp.</summary>
    internal int Read(Span<byte> destination)
    {
        var count = Math.Min(destination.Length, RemainingBytes);
        if (count > 0)
        {
            data.Span.Slice(offset, count).CopyTo(destination);
            offset += count;
        }

        return count;
    }

    /// <summary>FReadEndian from ccutil/serialis.cpp.</summary>
    internal int ReadEndian(Span<byte> destination, int itemSize, int count)
    {
        if (itemSize <= 0 || count < 0)
        {
            return 0;
        }

        var fullItems = Math.Min(count, Math.Min(RemainingBytes / itemSize, destination.Length / itemSize));
        var bytesToRead = checked(fullItems * itemSize);
        Read(destination[..bytesToRead]);
        if (swap && itemSize > 1)
        {
            for (var i = 0; i < fullItems; i++)
            {
                ReverseN(destination.Slice(i * itemSize, itemSize));
            }
        }

        return fullItems;
    }

    /// <summary>DeSerialize(T*) from ccutil/serialis.h.</summary>
    internal bool DeSerialize<T>(out T value) where T : unmanaged
    {
        value = default;
        Span<T> values = MemoryMarshal.CreateSpan(ref value, 1);
        return DeSerialize(values);
    }

    /// <summary>DeSerialize(T*, size_t) from ccutil/serialis.h.</summary>
    internal bool DeSerialize<T>(Span<T> values) where T : unmanaged
    {
        var bytes = MemoryMarshal.AsBytes(values);
        var itemSize = SizeOf<T>();
        if (values.Length > RemainingBytes / itemSize)
        {
            offset = data.Length;
            return false;
        }

        var read = Read(bytes);
        if (read != bytes.Length)
        {
            return false;
        }

        if (swap && itemSize > 1)
        {
            for (var index = 0; index < values.Length; index++)
            {
                ReverseN(bytes.Slice(index * itemSize, itemSize));
            }
        }

        return true;
    }

    /// <summary>DeSerializeSize from ccutil/serialis.cpp.</summary>
    internal bool DeSerializeSize(out int size)
    {
        size = 0;
        if (!DeSerialize(out uint unsignedSize))
        {
            return false;
        }

        if (unsignedSize > (uint)(data.Length / sizeof(uint)))
        {
            swap = !swap;
            unsignedSize = BinaryPrimitives.ReverseEndianness(unsignedSize);
        }

        if (unsignedSize > int.MaxValue)
        {
            return false;
        }

        size = (int)unsignedSize;
        return true;
    }

    /// <summary>DeSerializeSkip from ccutil/serialis.cpp.</summary>
    internal bool DeSerializeSkip(int itemSize = 1)
    {
        if (itemSize < 0 || !DeSerialize(out uint length))
        {
            return false;
        }

        if (length > int.MaxValue || (itemSize != 0 && length > (uint)(int.MaxValue / itemSize)))
        {
            return false;
        }

        return Skip((int)length * itemSize);
    }

    /// <summary>DeSerialize(std::string&amp;) from ccutil/serialis.cpp.</summary>
    internal bool DeSerialize(out string value)
    {
        value = string.Empty;
        if (!DeSerialize(out uint length) || length > RemainingBytes)
        {
            return false;
        }

        var bytes = data.Span.Slice(offset, (int)length);
        value = Encoding.UTF8.GetString(bytes);
        offset += (int)length;
        return true;
    }

    /// <summary>DeSerialize(std::vector&lt;char&gt;&amp;) from ccutil/serialis.cpp.</summary>
    internal bool DeSerialize(out byte[] value)
    {
        value = Array.Empty<byte>();
        if (!DeSerialize(out uint length) || length > RemainingBytes)
        {
            return false;
        }

        value = data.Slice(offset, (int)length).ToArray();
        offset += (int)length;
        return true;
    }

    /// <summary>DeSerialize(std::vector&lt;T&gt;&amp;) from ccutil/serialis.h.</summary>
    internal bool DeSerialize<T>(out T[] values) where T : unmanaged
    {
        values = Array.Empty<T>();
        if (!ReadVectorCount(out var count))
        {
            return false;
        }

        var itemSize = SizeOf<T>();
        if (count > RemainingBytes / itemSize)
        {
            return false;
        }

        try
        {
            values = new T[count];
        }
        catch (OutOfMemoryException)
        {
            values = Array.Empty<T>();
            return false;
        }

        if (!DeSerialize(values.AsSpan()))
        {
            values = Array.Empty<T>();
            return false;
        }

        return true;
    }

    /// <summary>DeSerialize(std::vector&lt;std::string&gt;&amp;) from ccutil/serialis.h.</summary>
    internal bool DeSerialize(out string[] values)
    {
        values = Array.Empty<string>();
        if (!ReadVectorCount(out var count) || count > RemainingBytes / sizeof(uint))
        {
            return false;
        }

        try
        {
            values = new string[count];
        }
        catch (OutOfMemoryException)
        {
            return false;
        }

        for (var i = 0; i < values.Length; i++)
        {
            if (!DeSerialize(out values[i]))
            {
                values = Array.Empty<string>();
                return false;
            }
        }

        return true;
    }

    /// <summary>DeSerialize(std::vector&lt;T&gt;&amp;) from ccutil/serialis.h.</summary>
    internal bool DeSerialize<T>(out T[] values, Func<TFile, T> readElement)
    {
        values = Array.Empty<T>();
        if (readElement == null || !ReadVectorCount(out var count) || count > RemainingBytes)
        {
            return false;
        }

        try
        {
            values = new T[count];
            for (var i = 0; i < values.Length; i++)
            {
                values[i] = readElement(this);
            }

            return true;
        }
        catch (OutOfMemoryException)
        {
            values = Array.Empty<T>();
            return false;
        }
        catch (InvalidDataException)
        {
            values = Array.Empty<T>();
            return false;
        }
    }

    /// <summary>Skip from ccutil/serialis.cpp.</summary>
    internal bool Skip(int count)
    {
        if (count < 0 || count > RemainingBytes)
        {
            offset = data.Length;
            return false;
        }

        offset += count;
        return true;
    }

    /// <summary>FGets from ccutil/serialis.cpp.</summary>
    internal int FGets(Span<byte> buffer)
    {
        if (buffer.IsEmpty)
        {
            return 0;
        }

        var count = 0;
        while (count + 1 < buffer.Length && offset < data.Length)
        {
            var current = data.Span[offset++];
            buffer[count++] = current;
            if (current == (byte)'\n')
            {
                break;
            }
        }

        if (count < buffer.Length)
        {
            buffer[count] = 0;
        }

        return count == 0 ? 0 : count;
    }

    /// <summary>FGets from ccutil/serialis.cpp.</summary>
    internal string? FGets(int bufferSize)
    {
        if (bufferSize <= 0)
        {
            return null;
        }

        var buffer = new byte[bufferSize];
        var count = FGets(buffer);
        return count == 0 ? null : Encoding.UTF8.GetString(buffer, 0, count);
    }

    /// <summary>sizeof(T) from ccutil/serialis.h using managed span metadata.</summary>
    private static int SizeOf<T>() where T : unmanaged
    {
        T value = default;
        return MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref value, 1)).Length;
    }

    /// <summary>ReverseN from ccutil/helpers.h.</summary>
    private static void ReverseN(Span<byte> bytes)
    {
        for (var left = 0; left < bytes.Length / 2; left++)
        {
            var right = bytes.Length - left - 1;
            (bytes[left], bytes[right]) = (bytes[right], bytes[left]);
        }
    }

    /// <summary>Open reset helper for Open from ccutil/serialis.cpp.</summary>
    private void Reset()
    {
        data = ReadOnlyMemory<byte>.Empty;
        offset = 0;
        swap = false;
    }

    /// <summary>std::vector count validation from ccutil/serialis.h.</summary>
    private bool ReadVectorCount(out int count)
    {
        count = 0;
        if (!DeSerialize(out uint unsignedCount) || unsignedCount > MaximumVectorElements ||
            unsignedCount > int.MaxValue)
        {
            return false;
        }

        count = (int)unsignedCount;
        return true;
    }
}
