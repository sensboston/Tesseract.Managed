// A sample of OcrModelStore: gets a language model into the per-user cache (or finds it) and prints the folder.
//
//   tesseract-download-model [--lang eng] [--fast] [--cache DIR]
//
// Without options it gets the best English model into the default cache folder; --fast gets the fast one.
using System;
using System.Threading.Tasks;
using Tesseract;

namespace Tesseract.Samples.DownloadModel;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        string language = "eng";
        ModelVariant variant = ModelVariant.Best;
        string cache = OcrModelStore.DefaultCacheDirectory;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--lang" when i + 1 < args.Length:
                    language = args[++i];
                    break;
                case "--cache" when i + 1 < args.Length:
                    cache = args[++i];
                    break;
                case "--fast":
                    variant = ModelVariant.Fast;
                    break;
                case "--best":
                    variant = ModelVariant.Best;
                    break;
                default:
                    Console.Error.WriteLine("usage: tesseract-download-model [--lang eng] [--fast] [--cache DIR]");
                    return 1;
            }
        }

        var store = new OcrModelStore(cache);
        try
        {
            ResolvedModel? found = store.Resolve(language, variant);
            if (found != null)
            {
                Console.WriteLine(found.Path + (found.Verified ? string.Empty : " (not verified)"));
                return 0;
            }
            long last = -1;
            var progress = new Progress<ModelDownloadProgress>(p =>
            {
                long percent = p.TotalBytes is long total && total > 0 ? p.BytesReceived * 100 / total : 0;
                if (percent != last)
                {
                    last = percent;
                    Console.Error.Write("\r" + p.Language + " " + percent + "%");
                }
            });
            string folder = await store.EnsureAsync(language, variant, progress);
            Console.Error.WriteLine();
            Console.WriteLine(store.Resolve(language, variant)?.Path ?? folder);
            return 0;
        }
        catch (ArgumentException exception)
        {
            Console.Error.WriteLine(exception.Message);
            return 1;
        }
        catch (OcrException exception)
        {
            Console.Error.WriteLine(exception.Message);
            return 2;
        }
    }
}
