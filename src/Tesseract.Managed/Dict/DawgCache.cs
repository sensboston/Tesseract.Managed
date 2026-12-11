// Port of Tesseract 5.5.5 src/dict/dawg_cache.h and src/dict/dawg_cache.cpp: a cache of the
// squished dawgs loaded from traineddata components, shared by the Dict objects of an engine.

using System;
using System.Collections.Generic;
using Tesseract.CCStruct;
using Tesseract.CCUtil;

namespace Tesseract.Dict;

/// <summary>Cache of dawgs loaded from traineddata components (dawg_cache.h: class DawgCache).</summary>
internal sealed class DawgCache
{
    private static readonly object registryLock = new object();
    private static readonly List<WeakReference<DawgCache>> registry = new List<WeakReference<DawgCache>>();

    private readonly ObjectCache<Dawg> dawgs_ = new ObjectCache<Dawg>();

    // dawg_cache.cpp: GlobalDawgCache::DeleteUnusedDawgs effect across the caches used by engines.
    internal static void DeleteUnusedDawgsInAllCaches()
    {
        lock (registryLock)
        {
            for (int i = registry.Count - 1; i >= 0; i--)
            {
                if (registry[i].TryGetTarget(out DawgCache? cache))
                {
                    cache.DeleteUnusedDawgs();
                }
                else
                {
                    registry.RemoveAt(i);
                }
            }
        }
    }

    // DawgCache constructor.
    internal DawgCache()
    {
        lock (registryLock)
        {
            registry.Add(new WeakReference<DawgCache>(this));
        }
    }

    // dawg_cache.h: DawgCache::GetSquishedDawg.
    internal Dawg? GetSquishedDawg(string lang, TessdataType tessdata_dawg_type, int debug_level, TessdataManager data_file)
    {
        var data_id = data_file.GetDataFileName();
        data_id += TessdataManager.SuffixForType(tessdata_dawg_type);
        var loader = new DawgLoader(lang, tessdata_dawg_type, debug_level, data_file);
        return dawgs_.Get(data_id, loader.Load);
    }

    // dawg_cache.h: DawgCache::FreeDawg. If we manage the given dawg, decrement its count, and
    // possibly delete it if the count reaches zero. If dawg is unknown to us, return false.
    internal bool FreeDawg(Dawg? dawg)
    {
        return dawgs_.Free(dawg);
    }

    // dawg_cache.h: DawgCache::DeleteUnusedDawgs. Free up any currently unused dawgs.
    internal void DeleteUnusedDawgs()
    {
        dawgs_.DeleteUnusedObjects();
    }

    // dawg_cache.cpp: struct DawgLoader.
    private sealed class DawgLoader
    {
        private readonly string lang_;
        private readonly TessdataManager data_file_;
        private readonly TessdataType tessdata_dawg_type_;
        private readonly int dawg_debug_level_;

        // dawg_cache.cpp: DawgLoader::DawgLoader.
        internal DawgLoader(string lang, TessdataType tessdata_dawg_type, int dawg_debug_level, TessdataManager data_file)
        {
            lang_ = lang;
            data_file_ = data_file;
            tessdata_dawg_type_ = tessdata_dawg_type;
            dawg_debug_level_ = dawg_debug_level;
        }

        // dawg_cache.cpp: DawgLoader::Load.
        internal Dawg? Load()
        {
            var fp = new TFile();
            if (!data_file_.GetComponent(tessdata_dawg_type_, fp))
            {
                return null;
            }
            DawgType dawg_type;
            PermuterType perm_type;
            switch (tessdata_dawg_type_)
            {
                case TessdataType.TESSDATA_PUNC_DAWG:
                case TessdataType.TESSDATA_LSTM_PUNC_DAWG:
                    dawg_type = DawgType.DAWG_TYPE_PUNCTUATION;
                    perm_type = PermuterType.PUNC_PERM;
                    break;
                case TessdataType.TESSDATA_SYSTEM_DAWG:
                case TessdataType.TESSDATA_LSTM_SYSTEM_DAWG:
                    dawg_type = DawgType.DAWG_TYPE_WORD;
                    perm_type = PermuterType.SYSTEM_DAWG_PERM;
                    break;
                case TessdataType.TESSDATA_NUMBER_DAWG:
                case TessdataType.TESSDATA_LSTM_NUMBER_DAWG:
                    dawg_type = DawgType.DAWG_TYPE_NUMBER;
                    perm_type = PermuterType.NUMBER_PERM;
                    break;
                case TessdataType.TESSDATA_BIGRAM_DAWG:
                    dawg_type = DawgType.DAWG_TYPE_WORD; // doesn't actually matter
                    perm_type = PermuterType.COMPOUND_PERM; // doesn't actually matter
                    break;
                case TessdataType.TESSDATA_UNAMBIG_DAWG:
                    dawg_type = DawgType.DAWG_TYPE_WORD;
                    perm_type = PermuterType.SYSTEM_DAWG_PERM;
                    break;
                case TessdataType.TESSDATA_FREQ_DAWG:
                    dawg_type = DawgType.DAWG_TYPE_WORD;
                    perm_type = PermuterType.FREQ_DAWG_PERM;
                    break;
                default:
                    return null;
            }
            var retval = new SquishedDawg(dawg_type, lang_, perm_type, dawg_debug_level_);
            if (retval.Load(fp))
            {
                return retval;
            }
            return null;
        }
    }
}
