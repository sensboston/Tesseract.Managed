// Port of Tesseract 5.5.5 src/ccutil/object_cache.h.
//
// Differences forced by managed code: objects are garbage collected, so "delete" in
// DeleteUnusedObjects and in the destructor only drops the reference, and the destructor
// (which in upstream prints a leak warning for objects that are still in use) is not ported.

using System;
using System.Collections.Generic;

namespace Tesseract.CCUtil;

/// <summary>
/// A simple object cache which maps a string to an object of type T. Usually, these are
/// expensive objects that are loaded from disk. Reference counting is performed, so every
/// Get() needs to be followed later by a Free(). Actual deletion is accomplished by
/// DeleteUnusedObjects() (object_cache.h: class ObjectCache).
/// </summary>
internal sealed class ObjectCache<T>
    where T : class
{
    // object_cache.h: ObjectCache::ReferenceCount.
    private sealed class ReferenceCount
    {
        // A unique ID to identify the object (think path on disk).
        internal string id = string.Empty;

        // A copy of the object in memory.
        internal T? obj;

        // A count of the number of active users of this object.
        internal int count;
    }

    private readonly object mu_ = new object();
    private readonly List<ReferenceCount> cache_ = new List<ReferenceCount>();

    // object_cache.h: ObjectCache::Get. Return the object identified by id. If we haven't yet
    // loaded the object, use loader to load it. If loader fails to load it, record a null
    // entry in the cache and return null -- further attempts to load will fail (even with a
    // different loader) until DeleteUnusedObjects() is called.
    internal T? Get(string id, Func<T?> loader)
    {
        lock (mu_)
        {
            foreach (var it in cache_)
            {
                if (id == it.id)
                {
                    var found = it.obj;
                    if (it.obj != null)
                    {
                        it.count++;
                    }
                    return found;
                }
            }
            var rc = new ReferenceCount();
            cache_.Add(rc);
            rc.id = id;
            var retval = rc.obj = loader();
            rc.count = retval != null ? 1 : 0;
            return retval;
        }
    }

    // object_cache.h: ObjectCache::Free. Decrement the count for t. Return whether we knew
    // about the given object.
    internal bool Free(T? t)
    {
        if (t == null)
        {
            return false;
        }
        lock (mu_)
        {
            foreach (var it in cache_)
            {
                if (ReferenceEquals(it.obj, t))
                {
                    --it.count;
                    return true;
                }
            }
            return false;
        }
    }

    // object_cache.h: ObjectCache::DeleteUnusedObjects.
    internal void DeleteUnusedObjects()
    {
        lock (mu_)
        {
            cache_.RemoveAll(it => it.count <= 0);
        }
    }
}
