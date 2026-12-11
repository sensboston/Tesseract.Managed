// The .NET facade (layer 2, M5.6 step B): the loaded model. No counterpart in upstream; it wraps TessModel.
using System;
using System.Collections.Generic;
using System.IO;
using Tesseract.CCUtil;

namespace Tesseract;

/// <summary>
/// The loaded .traineddata of one or more languages: immutable, safe to share between threads and engines. Load it once and
/// give it to an <see cref="OcrEngine"/> or an <see cref="OcrEnginePool"/>. It holds managed memory only, so there is
/// nothing to dispose.
/// </summary>
public sealed class OcrModel
{
    private readonly TessModel model_;

    private OcrModel(TessModel model, IReadOnlyList<string> languages)
    {
        model_ = model;
        Languages = languages;
    }

    /// <summary>The language codes of the model, for example "eng" and "deu".</summary>
    public IReadOnlyList<string> Languages { get; }

    // The layer 1 model, for the engines of the facade.
    internal TessModel Model => model_;

    /// <summary>Loads the traineddata files of one or more languages from a directory, with <see cref="OcrLimits.Default"/>.</summary>
    /// <param name="tessdataDir">The directory with the .traineddata files.</param>
    /// <param name="languages">The languages: "eng", or several, or "eng+deu" in one string.</param>
    /// <returns>The model.</returns>
    /// <exception cref="OcrException">No language could be loaded.</exception>
    /// <exception cref="OcrLimitExceededException">A file is larger than <see cref="OcrLimits.MaxModelBytes"/>.</exception>
    public static OcrModel Load(string tessdataDir, params string[] languages)
    {
        return Load(tessdataDir, OcrLimits.Default, languages);
    }

    /// <summary>Loads the traineddata files of one or more languages from a directory.</summary>
    /// <param name="tessdataDir">The directory with the .traineddata files.</param>
    /// <param name="limits">The limits; only <see cref="OcrLimits.MaxModelBytes"/> applies, to every file.</param>
    /// <param name="languages">The languages: "eng", or several, or "eng+deu" in one string.</param>
    /// <returns>The model.</returns>
    /// <exception cref="OcrException">No language could be loaded.</exception>
    /// <exception cref="OcrLimitExceededException">A file is larger than <see cref="OcrLimits.MaxModelBytes"/>.</exception>
    public static OcrModel Load(string tessdataDir, OcrLimits limits, params string[] languages)
    {
        ArgumentNullException.ThrowIfNull(tessdataDir);
        ArgumentNullException.ThrowIfNull(limits);
        ArgumentNullException.ThrowIfNull(languages);
        limits.Validate();
        string joined = string.Join("+", languages);
        var codes = new List<string>(joined.Split('+', StringSplitOptions.RemoveEmptyEntries));
        if (codes.Count == 0)
        {
            throw new ArgumentException("At least one language is required.", nameof(languages));
        }
        try
        {
            return new OcrModel(TessModel.Load(tessdataDir, joined, limits.MaxModelBytes), codes.AsReadOnly());
        }
        catch (InvalidOperationException exception)
        {
            throw new OcrException(exception.Message, exception);
        }
        catch (TessErrorException exception)
        {
            // upstream: ASSERT_HOST (a traineddata file whose parts contradict each other) aborts the process.
            throw new OcrException("The model is not usable: " + exception.Message, exception);
        }
    }

    /// <summary>Loads one language from a stream that holds a .traineddata file, with <see cref="OcrLimits.Default"/>.</summary>
    /// <param name="traineddata">The stream; it is read to the end.</param>
    /// <param name="language">The language code of the data, for example "eng".</param>
    /// <returns>The model.</returns>
    /// <exception cref="OcrException">The data is not a usable traineddata file.</exception>
    /// <exception cref="OcrLimitExceededException">The stream is longer than <see cref="OcrLimits.MaxModelBytes"/>.</exception>
    public static OcrModel Load(Stream traineddata, string language)
    {
        return Load(traineddata, language, OcrLimits.Default);
    }

    /// <summary>Loads one language from a stream that holds a .traineddata file.</summary>
    /// <param name="traineddata">The stream; it is read to the end, but not past the limit.</param>
    /// <param name="language">The language code of the data, for example "eng".</param>
    /// <param name="limits">The limits; only <see cref="OcrLimits.MaxModelBytes"/> applies.</param>
    /// <returns>The model.</returns>
    /// <exception cref="OcrException">The data is not a usable traineddata file.</exception>
    /// <exception cref="OcrLimitExceededException">The stream is longer than <see cref="OcrLimits.MaxModelBytes"/>.</exception>
    public static OcrModel Load(Stream traineddata, string language, OcrLimits limits)
    {
        ArgumentNullException.ThrowIfNull(traineddata);
        ArgumentNullException.ThrowIfNull(language);
        ArgumentNullException.ThrowIfNull(limits);
        limits.Validate();
        long allowed = Math.Min(limits.MaxModelBytes, OcrLimits.MaxArrayBytes);
        using var copy = new MemoryStream();
        var buffer = new byte[81920];
        int count;
        while ((count = traineddata.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (copy.Length + count > allowed)
            {
                throw new OcrLimitExceededException(OcrLimit.ModelBytes, copy.Length + count, allowed);
            }
            copy.Write(buffer, 0, count);
        }
        return Load(copy.ToArray(), language, limits);
    }

    /// <summary>Loads one language from the bytes of a .traineddata file, with <see cref="OcrLimits.Default"/>.</summary>
    /// <param name="traineddata">The content of the file.</param>
    /// <param name="language">The language code of the data, for example "eng".</param>
    /// <returns>The model.</returns>
    /// <exception cref="OcrException">The data is not a usable traineddata file.</exception>
    /// <exception cref="OcrLimitExceededException">The data is longer than <see cref="OcrLimits.MaxModelBytes"/>.</exception>
    public static OcrModel Load(byte[] traineddata, string language)
    {
        return Load(traineddata, language, OcrLimits.Default);
    }

    /// <summary>Loads one language from the bytes of a .traineddata file.</summary>
    /// <param name="traineddata">The content of the file.</param>
    /// <param name="language">The language code of the data, for example "eng".</param>
    /// <param name="limits">The limits; only <see cref="OcrLimits.MaxModelBytes"/> applies.</param>
    /// <returns>The model.</returns>
    /// <exception cref="OcrException">The data is not a usable traineddata file.</exception>
    /// <exception cref="OcrLimitExceededException">The data is longer than <see cref="OcrLimits.MaxModelBytes"/>.</exception>
    public static OcrModel Load(byte[] traineddata, string language, OcrLimits limits)
    {
        ArgumentNullException.ThrowIfNull(traineddata);
        ArgumentNullException.ThrowIfNull(language);
        ArgumentNullException.ThrowIfNull(limits);
        limits.Validate();
        limits.CheckBytes(OcrLimit.ModelBytes, traineddata.Length, limits.MaxModelBytes);
        try
        {
            return new OcrModel(TessModel.Load(traineddata, language), new[] { language });
        }
        catch (InvalidOperationException exception)
        {
            throw new OcrException(exception.Message, exception);
        }
        catch (TessErrorException exception)
        {
            // upstream: ASSERT_HOST (a traineddata file whose parts contradict each other) aborts the process.
            throw new OcrException("The model is not usable: " + exception.Message, exception);
        }
    }
}
