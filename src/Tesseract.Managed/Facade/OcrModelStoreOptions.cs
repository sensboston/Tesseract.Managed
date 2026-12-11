// The .NET facade (layer 2): the options and the result of the model lookup. No counterpart in upstream.
using System.Collections.Generic;

namespace Tesseract;

/// <summary>Where a model file that <see cref="OcrModelStore"/> found comes from.</summary>
public enum ModelSource
{
    /// <summary>A folder that the application named in <see cref="OcrModelStoreOptions.ExplicitDirectories"/>.</summary>
    Explicit,

    /// <summary>The <c>tessdata/&lt;variant&gt;</c> folder next to the application, where the model packages put their files.</summary>
    Package,

    /// <summary>The folder of the environment variable TESSDATA_PREFIX.</summary>
    Environment,

    /// <summary>The per-user cache folder, also for a file that was downloaded by the call.</summary>
    Cache,
}

/// <summary>A model file that the store found.</summary>
/// <param name="Path">The full path of the .traineddata file.</param>
/// <param name="Source">The place of the file.</param>
/// <param name="Verified">
/// True when size and SHA-256 match the manifest of the pinned commit. False means an external file: it is used only because
/// its LSTM component can be read, and nothing is known about its version.
/// </param>
/// <param name="Directory">The tessdata folder that holds the file, for <see cref="OcrModel.Load(string, string[])"/>.</param>
public sealed record ResolvedModel(string Path, ModelSource Source, bool Verified, string Directory);

/// <summary>The settings of an <see cref="OcrModelStore"/>.</summary>
public sealed class OcrModelStoreOptions
{
    /// <summary>The writable folder for the downloads; null uses <see cref="OcrModelStore.DefaultCacheDirectory"/>.</summary>
    public string? CacheDirectory { get; set; }

    /// <summary>
    /// Folders to look in first, in this order. Files in them are read only. They hold files named
    /// <c>&lt;language&gt;.traineddata</c> directly.
    /// </summary>
    public IList<string> ExplicitDirectories { get; } = new List<string>();
}
