// Port of ccutil/elst2.h (Tesseract 5.5.5): IntrusiveList, also known as ELIST2.
//
// A doubly linked circular list whose link field is embedded in the element (T derives from
// IntrusiveList<T>.Link). The list stores only a pointer to its last element; the
// first element is last.next. Iterators keep prev / current / next and the cycle point, and
// support mutation while iterating: this is relied on all over textord, so the semantics must
// stay exactly as upstream, including the state after Extract().
// Upstream declares assign_to_sublist without a definition, so it is omitted.
//
// Rules of this port:
// - Behavior follows the upstream release build (NDEBUG). Checks that upstream performs only
//   without NDEBUG become Debug.Assert. Checks that upstream always performs (for example
//   BAD_SUBLIST in extract_sublist, LIST_NOT_EMPTY in assign_to_sublist) throw
//   TessErrorException.
// - C++ copies iterators by value (Iterator temp_it = *this). In C# the iterator is a class,
//   so every such copy must be explicit: new Iterator(other) or other.Clone().
// - clear() in C++ deletes the elements. Here Clear() unlinks them and sets each next to null.
// - Sorting uses StdAlgorithms.Sort (exact std::sort of libstdc++), comparator(a, b) < 0.

using System;
using System.Diagnostics;

namespace Tesseract.CCUtil;

internal sealed class IntrusiveList<T>
    where T : IntrusiveList<T>.Link
{
    /// <summary>Base class of every element type: the embedded link (ELIST2_LINK).</summary>
    public abstract class Link
    {
        internal T? prev;
        internal T? next;

        /// <summary>The C++ copy constructor and assignment reset the link; call this after
        /// copying an element field by field.</summary>
        protected void ResetLink()
        {
            prev = null;
            next = null;
        }
    }

    /// <summary>ELIST2_ITERATOR.</summary>
    public sealed class Iterator
    {
        internal IntrusiveList<T>? list;
        internal T? prev;
        internal T? current;
        internal T? next;
        internal T? cycle_pt;
        internal bool ex_current_was_last;
        internal bool ex_current_was_cycle_pt;
        internal bool started_cycling;

        /// <summary>Iterator with no list.</summary>
        // Contract default constructor (the upstream default constructor is deleted).
        public Iterator()
        {

        }

        /// <summary>Iterator set to the start of <paramref name="listToIterate"/>.</summary>
        // elst2.h: Iterator::Iterator
        public Iterator(IntrusiveList<T> listToIterate)
        {
            SetToList(listToIterate);
        }

        /// <summary>Copy of another iterator: all fields copied (C++ copy by value).</summary>
        // elst2.h: Iterator::Iterator (copy)
        public Iterator(Iterator other)
        {
            list = other.list;
            prev = other.prev;
            current = other.current;
            next = other.next;
            cycle_pt = other.cycle_pt;
            ex_current_was_last = other.ex_current_was_last;
            ex_current_was_cycle_pt = other.ex_current_was_cycle_pt;
            started_cycling = other.started_cycling;
        }

        /// <summary>Assignment of another iterator into this existing object: all fields copied
        /// (C++ copy assignment by value) without allocating a new iterator.</summary>
        // elst2.h: Iterator copy assignment
        public void CopyFrom(Iterator other)
        {
            list = other.list;
            prev = other.prev;
            current = other.current;
            next = other.next;
            cycle_pt = other.cycle_pt;
            ex_current_was_last = other.ex_current_was_last;
            ex_current_was_cycle_pt = other.ex_current_was_cycle_pt;
            started_cycling = other.started_cycling;
        }

        /// <summary>Same as <see cref="Iterator(Iterator)"/>.</summary>
        // elst2.h: Iterator::Iterator (copy)
        public Iterator Clone()
        {
            return new Iterator(this);
        }

        // elst2.h: Iterator::set_to_list
        public void SetToList(IntrusiveList<T> listToIterate)
        {
            Debug.Assert(listToIterate != null);
            list = listToIterate;
            prev = list!.last;
            current = list.First();
            next = current?.next;
            cycle_pt = null;
            started_cycling = false;
            ex_current_was_last = false;
            ex_current_was_cycle_pt = false;
        }
        // elst2.h: Iterator::add_after_then_move
        public void AddAfterThenMove(T newElement)
        {
            Debug.Assert(list != null && newElement != null && newElement.next == null);
            T new_element = newElement!;
            if (list!.Empty())
            {
                new_element.next = new_element;
                new_element.prev = new_element;
                list.last = new_element;
                prev = new_element;
                next = new_element;
            }
            else
            {
                new_element.next = next;
                next!.prev = new_element;
                if (current != null)
                {
                    new_element.prev = current;
                    current.next = new_element;
                    prev = current;
                    if (current == list.last)
                    {
                        list.last = new_element;
                    }
                }
                else
                {
                    new_element.prev = prev;
                    prev!.next = new_element;
                    if (ex_current_was_last)
                    {
                        list.last = new_element;
                    }
                    if (ex_current_was_cycle_pt)
                    {
                        cycle_pt = new_element;
                    }
                }
            }
            current = new_element;
        }
        // elst2.h: Iterator::add_after_stay_put
        public void AddAfterStayPut(T newElement)
        {
            Debug.Assert(list != null && newElement != null && newElement.next == null);
            T new_element = newElement!;
            if (list!.Empty())
            {
                new_element.next = new_element;
                new_element.prev = new_element;
                list.last = new_element;
                prev = new_element;
                next = new_element;
                ex_current_was_last = false;
                current = null;
            }
            else
            {
                new_element.next = next;
                next!.prev = new_element;
                if (current != null)
                {
                    new_element.prev = current;
                    current.next = new_element;
                    if (prev == current)
                    {
                        prev = new_element;
                    }
                    if (current == list.last)
                    {
                        list.last = new_element;
                    }
                }
                else
                {
                    new_element.prev = prev;
                    prev!.next = new_element;
                    if (ex_current_was_last)
                    {
                        list.last = new_element;
                        ex_current_was_last = false;
                    }
                }
                next = new_element;
            }
        }
        // elst2.h: Iterator::add_before_then_move
        public void AddBeforeThenMove(T newElement)
        {
            Debug.Assert(list != null && newElement != null && newElement.next == null);
            T new_element = newElement!;
            if (list!.Empty())
            {
                new_element.next = new_element;
                new_element.prev = new_element;
                list.last = new_element;
                prev = new_element;
                next = new_element;
            }
            else
            {
                prev!.next = new_element;
                new_element.prev = prev;
                if (current != null)
                {
                    new_element.next = current;
                    current.prev = new_element;
                    next = current;
                }
                else
                {
                    new_element.next = next;
                    next!.prev = new_element;
                    if (ex_current_was_last)
                    {
                        list.last = new_element;
                    }
                    if (ex_current_was_cycle_pt)
                    {
                        cycle_pt = new_element;
                    }
                }
            }
            current = new_element;
        }
        // elst2.h: Iterator::add_before_stay_put
        public void AddBeforeStayPut(T newElement)
        {
            Debug.Assert(list != null && newElement != null && newElement.next == null);
            T new_element = newElement!;
            if (list!.Empty())
            {
                new_element.next = new_element;
                new_element.prev = new_element;
                list.last = new_element;
                prev = new_element;
                next = new_element;
                ex_current_was_last = true;
                current = null;
            }
            else
            {
                prev!.next = new_element;
                new_element.prev = prev;
                if (current != null)
                {
                    new_element.next = current;
                    current.prev = new_element;
                    if (next == current)
                    {
                        next = new_element;
                    }
                }
                else
                {
                    new_element.next = next;
                    next!.prev = new_element;
                    if (ex_current_was_last)
                    {
                        list.last = new_element;
                    }
                }
                prev = new_element;
            }
        }
        // elst2.h: Iterator::add_list_after
        public void AddListAfter(IntrusiveList<T> listToAdd)
        {
            Debug.Assert(list != null && listToAdd != null);
            IntrusiveList<T> list_to_add = listToAdd!;
            if (!list_to_add.Empty())
            {
                if (list!.Empty())
                {
                    list.last = list_to_add.last;
                    prev = list.last;
                    next = list.First();
                    ex_current_was_last = true;
                    current = null;
                }
                else if (current != null)
                {
                    current.next = list_to_add.First();
                    current.next!.prev = current;
                    if (current == list.last)
                    {
                        list.last = list_to_add.last;
                    }
                    list_to_add.last!.next = next;
                    next!.prev = list_to_add.last;
                    next = current.next;
                }
                else
                {
                    prev!.next = list_to_add.First();
                    prev.next!.prev = prev;
                    if (ex_current_was_last)
                    {
                        list.last = list_to_add.last;
                        ex_current_was_last = false;
                    }
                    list_to_add.last!.next = next;
                    next!.prev = list_to_add.last;
                    next = prev.next;
                }
                list_to_add.last = null;
            }
        }
        // elst2.h: Iterator::add_list_before
        public void AddListBefore(IntrusiveList<T> listToAdd)
        {
            Debug.Assert(list != null && listToAdd != null);
            IntrusiveList<T> list_to_add = listToAdd!;
            if (!list_to_add.Empty())
            {
                if (list!.Empty())
                {
                    list.last = list_to_add.last;
                    prev = list.last;
                    current = list.First();
                    next = current!.next;
                    ex_current_was_last = false;
                }
                else
                {
                    prev!.next = list_to_add.First();
                    prev.next!.prev = prev;
                    if (current != null)
                    {
                        list_to_add.last!.next = current;
                        current.prev = list_to_add.last;
                    }
                    else
                    {
                        list_to_add.last!.next = next;
                        next!.prev = list_to_add.last;
                        if (ex_current_was_last)
                        {
                            list.last = list_to_add.last;
                        }
                        if (ex_current_was_cycle_pt)
                        {
                            cycle_pt = prev.next;
                        }
                    }
                    current = prev.next;
                    next = current!.next;
                }
                list_to_add.last = null;
            }
        }
        // elst2.h: Iterator::data
        public T Data()
        {
            Debug.Assert(list != null && current != null);
            return current!;
        }
        // elst2.h: Iterator::data_relative
        public T DataRelative(int offset)
        {
            Debug.Assert(list != null && !list.Empty());
            T? ptr;
            if (offset < 0)
            {
                ptr = current ?? next;
                while (offset++ < 0)
                {
                    ptr = ptr!.prev;
                }
            }
            else
            {
                ptr = current ?? prev;
                while (offset-- > 0)
                {
                    ptr = ptr!.next;
                }
            }
            Debug.Assert(ptr != null);
            return ptr!;
        }
        // elst2.h: Iterator::forward
        public T? Forward()
        {
            Debug.Assert(list != null);
            if (list!.Empty())
            {
                return null;
            }
            if (current != null)
            {
                prev = current;
                started_cycling = true;
                current = current.next;
            }
            else
            {
                if (ex_current_was_cycle_pt)
                {
                    cycle_pt = next;
                }
                current = next;
            }
            Debug.Assert(current != null);
            next = current!.next;
            Debug.Assert(next != null);
            return current;
        }
        // elst2.h: Iterator::backward
        public T? Backward()
        {
            Debug.Assert(list != null);
            if (list!.Empty())
            {
                return null;
            }
            if (current != null)
            {
                next = current;
                started_cycling = true;
                current = current.prev;
            }
            else
            {
                if (ex_current_was_cycle_pt)
                {
                    cycle_pt = prev;
                }
                current = prev;
            }
            Debug.Assert(current != null && prev != null);
            prev = current!.prev;
            return current;
        }
        // elst2.h: Iterator::extract
        public T? Extract()
        {
            Debug.Assert(list != null && current != null);
            if (list!.Singleton())
            {
                prev = null;
                next = null;
                list.last = null;
            }
            else
            {
                prev!.next = next;
                next!.prev = prev;
                ex_current_was_last = current == list.last;
                if (ex_current_was_last)
                {
                    list.last = prev;
                }
            }
            ex_current_was_cycle_pt = current == cycle_pt;
            T extracted_link = current!;
            extracted_link.next = null;
            extracted_link.prev = null;
            current = null;
            return extracted_link;
        }
        // elst2.h: Iterator::move_to_first
        public T? MoveToFirst()
        {
            Debug.Assert(list != null);
            current = list!.First();
            prev = list.last;
            next = current?.next;
            return current;
        }
        // elst2.h: Iterator::move_to_last
        public T? MoveToLast()
        {
            Debug.Assert(list != null);
            current = list!.last;
            prev = current?.prev;
            next = current?.next;
            return current;
        }
        // elst2.h: Iterator::mark_cycle_pt
        public void MarkCyclePt()
        {
            Debug.Assert(list != null);
            if (current != null)
            {
                cycle_pt = current;
            }
            else
            {
                ex_current_was_cycle_pt = true;
            }
            started_cycling = false;
        }
        // elst2.h: Iterator::empty
        public bool Empty()
        {
            Debug.Assert(list != null);
            return list!.Empty();
        }
        // elst2.h: Iterator::current_extracted
        public bool CurrentExtracted()
        {
            return current == null;
        }
        // elst2.h: Iterator::at_first
        public bool AtFirst()
        {
            Debug.Assert(list != null);
            return list!.Empty() || current == list.First() ||
                (current == null && prev == list.last && !ex_current_was_last);
        }
        // elst2.h: Iterator::at_last
        public bool AtLast()
        {
            Debug.Assert(list != null);
            return list!.Empty() || current == list.last ||
                (current == null && prev == list.last && ex_current_was_last);
        }
        // elst2.h: Iterator::cycled_list
        public bool CycledList()
        {
            Debug.Assert(list != null);
            return list!.Empty() || (current == cycle_pt && started_cycling);
        }
        // elst2.h: Iterator::add_to_end
        public void AddToEnd(T newElement)
        {
            Debug.Assert(list != null && newElement != null && newElement.next == null);
            T new_element = newElement!;
            if (AtLast())
            {
                AddAfterStayPut(new_element);
            }
            else if (AtFirst())
            {
                AddBeforeStayPut(new_element);
                list!.last = new_element;
            }
            else
            {
                new_element.next = list!.last!.next;
                new_element.prev = list.last;
                list.last.next!.prev = new_element;
                list.last.next = new_element;
                list.last = new_element;
            }
        }
        // elst2.h: Iterator::exchange
        public void Exchange(Iterator otherIt)
        {
            Debug.Assert(list != null && otherIt != null && otherIt.list != null);
            Iterator other_it = otherIt!;
            if (list!.Empty() || other_it.list!.Empty() || current == other_it.current)
            {
                return;
            }
            if (current == null || other_it.current == null)
            {
                throw new TessErrorException("Can't exchange deleted elements of lists");
            }
            if (next == other_it.current || other_it.next == current)
            {
                if (next == other_it.current && other_it.next == current)
                {
                    prev = current;
                    next = current;
                    other_it.prev = other_it.current;
                    other_it.next = other_it.current;
                }
                else if (other_it.next == current)
                {
                    other_it.prev!.next = current;
                    other_it.current.next = next;
                    other_it.current.prev = current;
                    current.next = other_it.current;
                    current.prev = other_it.prev;
                    next!.prev = other_it.current;
                    other_it.next = other_it.current;
                    prev = current;
                }
                else
                {
                    prev!.next = other_it.current;
                    current.next = other_it.next;
                    current.prev = other_it.current;
                    other_it.current.next = current;
                    other_it.current.prev = prev;
                    other_it.next!.prev = current;
                    next = current;
                    other_it.prev = other_it.current;
                }
            }
            else
            {
                prev!.next = other_it.current;
                current.next = other_it.next;
                current.prev = other_it.prev;
                next!.prev = other_it.current;
                other_it.prev!.next = current;
                other_it.current.next = next;
                other_it.current.prev = prev;
                other_it.next!.prev = current;
            }
            if (list.last == current)
            {
                list.last = other_it.current;
            }
            if (other_it.list!.last == other_it.current)
            {
                other_it.list.last = current;
            }
            if (current == cycle_pt)
            {
                cycle_pt = other_it.cycle_pt;
            }
            if (other_it.current == other_it.cycle_pt)
            {
                other_it.cycle_pt = cycle_pt;
            }
            T old_current = current;
            current = other_it.current;
            other_it.current = old_current;
        }
        // elst2.h: Iterator::length
        public int Length()
        {
            return list!.Length();
        }
        // elst2.h: Iterator::sort
        public void Sort(Comparison<T> comparator)
        {
            Debug.Assert(list != null);
            list!.Sort(comparator);
            MoveToFirst();
        }
    }

    internal T? last;

    // elst2.h: IntrusiveList::First
    public T? First()
    {
        return last?.next;
    }
    // elst2.h: IntrusiveList::internal_clear
    public void Clear()
    {
        if (!Empty())
        {
            T? ptr = last!.next;
            last.next = null;
            last = null;
            while (ptr != null)
            {
                T? next = ptr.next;
                ptr.next = null;
                ptr.prev = null;
                ptr = next;
            }
        }
    }
    // elst2.h: IntrusiveList::deep_copy
    public void DeepCopy(IntrusiveList<T> srcList, Func<T, T> copier)
    {
        Iterator from_it = new Iterator(srcList);
        Iterator to_it = new Iterator(this);
        for (from_it.MarkCyclePt(); !from_it.CycledList(); from_it.Forward())
        {
            to_it.AddAfterThenMove(copier(from_it.Data()));
        }
    }
    // elst2.h: IntrusiveList::empty
    public bool Empty()
    {
        return last == null;
    }
    // elst2.h: IntrusiveList::singleton
    public bool Singleton()
    {
        return last != null && last == last.next;
    }
    // elst2.h: IntrusiveList::shallow_copy
    public void ShallowCopy(IntrusiveList<T> fromList)
    {
        last = fromList.last;
    }
    // elst2.h: IntrusiveList::length
    public int Length()
    {
        int count = 0;
        if (last != null)
        {
            count = 1;
            for (T? it = last.next; it != last; it = it!.next)
            {
                count++;
            }
        }
        return count;
    }
    // elst2.h: IntrusiveList::sort
    public void Sort(Comparison<T> comparator)
    {
        int count = Length();
        if (count > 0)
        {
            T[] elements = new T[count];
            Iterator it = new Iterator(this);
            int index = 0;
            for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
            {
                elements[index++] = it.Extract()!;
            }
            StdAlgorithms.Sort<T>(elements.AsSpan(), (a, b) => comparator(a, b) < 0);
            foreach (T current in elements)
            {
                it.AddToEnd(current);
            }
        }
    }
    // elst2.h: IntrusiveList::add_sorted
    public void AddSorted(Comparison<T> comparator, T newLink)
    {
        T new_link = newLink;
        if (last == null || comparator(last, new_link) < 0)
        {
            if (last == null)
            {
                new_link.next = new_link;
                new_link.prev = new_link;
            }
            else
            {
                new_link.next = last.next;
                new_link.prev = last;
                last.next = new_link;
                new_link.next!.prev = new_link;
            }
            last = new_link;
        }
        else
        {
            Iterator it = new Iterator(this);
            for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
            {
                T link = it.Data();
                if (comparator(link, new_link) > 0)
                {
                    break;
                }
            }
            if (it.CycledList())
            {
                it.AddToEnd(new_link);
            }
            else
            {
                it.AddBeforeThenMove(new_link);
            }
        }
    }
}
