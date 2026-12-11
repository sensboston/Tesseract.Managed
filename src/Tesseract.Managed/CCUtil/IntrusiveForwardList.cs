// Port of ccutil/elst.h (Tesseract 5.5.5): IntrusiveForwardList, also known as ELIST.
//
// A singly linked circular list whose link field is embedded in the element (T derives from
// IntrusiveForwardList<T>.Link). The list stores only a pointer to its last element; the
// first element is last.next. Iterators keep prev / current / next and the cycle point, and
// support mutation while iterating: this is relied on all over textord, so the semantics must
// stay exactly as upstream, including the state after Extract().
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

internal sealed class IntrusiveForwardList<T>
    where T : IntrusiveForwardList<T>.Link
{
    /// <summary>Base class of every element type: the embedded link (ELIST_LINK).</summary>
    public abstract class Link
    {
        internal T? next;

        /// <summary>The C++ copy constructor and assignment reset the link; call this after
        /// copying an element field by field.</summary>
        protected void ResetLink() => next = null;
    }

    /// <summary>ELIST_ITERATOR.</summary>
    public sealed class Iterator
    {
        internal IntrusiveForwardList<T>? list;
        internal T? prev;
        internal T? current;
        internal T? next;
        internal T? cycle_pt;
        internal bool ex_current_was_last;
        internal bool ex_current_was_cycle_pt;
        internal bool started_cycling;

        /// <summary>Iterator with no list (upstream default constructor).</summary>
        // elst.h: Iterator::Iterator
        public Iterator()
        {

        }

        /// <summary>Iterator set to the start of <paramref name="listToIterate"/>.</summary>
        // elst.h: Iterator::Iterator
        public Iterator(IntrusiveForwardList<T> listToIterate)
        {
            SetToList(listToIterate);
        }

        /// <summary>Copy of another iterator: all fields copied (C++ copy by value).</summary>
        // elst.h: Iterator::Iterator (copy)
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
        // elst.h: Iterator copy assignment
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
        // elst.h: Iterator::Iterator (copy)
        public Iterator Clone()
        {
            return new Iterator(this);
        }

        // elst.h: extract_sublist (private in upstream, used by assign_to_sublist).
        // elst.h: Iterator::extract_sublist
        internal T ExtractSublist(Iterator otherIt)
        {
            Debug.Assert(otherIt != null && list != null && list == otherIt.list && !list.Empty());
            Debug.Assert(current != null && otherIt!.current != null);
            Iterator other_it = otherIt!;
            Iterator temp_it = new Iterator(this);
            ex_current_was_last = false;
            other_it.ex_current_was_last = false;
            ex_current_was_cycle_pt = false;
            other_it.ex_current_was_cycle_pt = false;
            temp_it.MarkCyclePt();
            do
            {
                if (temp_it.CycledList())
                {
                    throw new TessErrorException("Can't find sublist end point in original list");
                }
                if (temp_it.AtLast())
                {
                    list!.last = prev;
                    ex_current_was_last = true;
                    other_it.ex_current_was_last = true;
                }
                if (temp_it.current == cycle_pt)
                {
                    ex_current_was_cycle_pt = true;
                }
                if (temp_it.current == other_it.cycle_pt)
                {
                    other_it.ex_current_was_cycle_pt = true;
                }
                temp_it.Forward();
            }
            while (temp_it.prev != other_it.current);
            other_it.current!.next = current;
            T end_of_new_list = other_it.current!;
            if (prev == other_it.current)
            {
                list!.last = null;
                prev = null;
                current = null;
                next = null;
                other_it.prev = null;
                other_it.current = null;
                other_it.next = null;
            }
            else
            {
                prev!.next = other_it.next;
                current = null;
                other_it.current = null;
                next = other_it.next;
                other_it.prev = prev;
            }
            return end_of_new_list;
        }

        // elst.h: Iterator::set_to_list
        public void SetToList(IntrusiveForwardList<T> listToIterate)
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
        // elst.h: Iterator::add_after_then_move
        public void AddAfterThenMove(T newElement)
        {
            Debug.Assert(list != null && newElement != null && newElement.next == null);
            T new_element = newElement!;
            if (list!.Empty())
            {
                new_element.next = new_element;
                list.last = new_element;
                prev = new_element;
                next = new_element;
            }
            else
            {
                new_element.next = next;
                if (current != null)
                {
                    current.next = new_element;
                    prev = current;
                    if (current == list.last)
                    {
                        list.last = new_element;
                    }
                }
                else
                {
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
        // elst.h: Iterator::add_after_stay_put
        public void AddAfterStayPut(T newElement)
        {
            Debug.Assert(list != null && newElement != null && newElement.next == null);
            T new_element = newElement!;
            if (list!.Empty())
            {
                new_element.next = new_element;
                list.last = new_element;
                prev = new_element;
                next = new_element;
                ex_current_was_last = false;
                current = null;
            }
            else
            {
                new_element.next = next;
                if (current != null)
                {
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
        // elst.h: Iterator::add_before_then_move
        public void AddBeforeThenMove(T newElement)
        {
            Debug.Assert(list != null && newElement != null && newElement.next == null);
            T new_element = newElement!;
            if (list!.Empty())
            {
                new_element.next = new_element;
                list.last = new_element;
                prev = new_element;
                next = new_element;
            }
            else
            {
                prev!.next = new_element;
                if (current != null)
                {
                    new_element.next = current;
                    next = current;
                }
                else
                {
                    new_element.next = next;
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
        // elst.h: Iterator::add_before_stay_put
        public void AddBeforeStayPut(T newElement)
        {
            Debug.Assert(list != null && newElement != null && newElement.next == null);
            T new_element = newElement!;
            if (list!.Empty())
            {
                new_element.next = new_element;
                list.last = new_element;
                prev = new_element;
                next = new_element;
                ex_current_was_last = true;
                current = null;
            }
            else
            {
                prev!.next = new_element;
                if (current != null)
                {
                    new_element.next = current;
                    if (next == current)
                    {
                        next = new_element;
                    }
                }
                else
                {
                    new_element.next = next;
                    if (ex_current_was_last)
                    {
                        list.last = new_element;
                    }
                }
                prev = new_element;
            }
        }
        // elst.h: Iterator::add_list_after
        public void AddListAfter(IntrusiveForwardList<T> listToAdd)
        {
            Debug.Assert(list != null && listToAdd != null);
            IntrusiveForwardList<T> list_to_add = listToAdd!;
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
                    if (current == list.last)
                    {
                        list.last = list_to_add.last;
                    }
                    list_to_add.last!.next = next;
                    next = current.next;
                }
                else
                {
                    prev!.next = list_to_add.First();
                    if (ex_current_was_last)
                    {
                        list.last = list_to_add.last;
                        ex_current_was_last = false;
                    }
                    list_to_add.last!.next = next;
                    next = prev.next;
                }
                list_to_add.last = null;
            }
        }
        // elst.h: Iterator::add_list_before
        public void AddListBefore(IntrusiveForwardList<T> listToAdd)
        {
            Debug.Assert(list != null && listToAdd != null);
            IntrusiveForwardList<T> list_to_add = listToAdd!;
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
                    if (current != null)
                    {
                        list_to_add.last!.next = current;
                    }
                    else
                    {
                        list_to_add.last!.next = next;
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
        // elst.h: Iterator::data
        public T Data()
        {
            Debug.Assert(list != null && current != null);
            return current!;
        }
        // elst.h: Iterator::data_relative
        public T DataRelative(int offset)
        {
            Debug.Assert(list != null && !list.Empty() && offset >= -1);
            T? ptr;
            if (offset == -1)
            {
                ptr = prev;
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
        // elst.h: Iterator::forward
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
        // elst.h: Iterator::extract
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
                ex_current_was_last = current == list.last;
                if (ex_current_was_last)
                {
                    list.last = prev;
                }
            }
            ex_current_was_cycle_pt = current == cycle_pt;
            T extracted_link = current!;
            extracted_link.next = null;
            current = null;
            return extracted_link;
        }
        // elst.h: Iterator::move_to_first
        public T? MoveToFirst()
        {
            Debug.Assert(list != null);
            current = list!.First();
            prev = list.last;
            next = current?.next;
            return current;
        }
        // elst.h: Iterator::move_to_last
        public T? MoveToLast()
        {
            Debug.Assert(list != null);
            while (current != list!.last)
            {
                Forward();
            }
            return current;
        }
        // elst.h: Iterator::mark_cycle_pt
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
        // elst.h: Iterator::empty
        public bool Empty()
        {
            Debug.Assert(list != null);
            return list!.Empty();
        }
        // elst.h: Iterator::current_extracted
        public bool CurrentExtracted()
        {
            return current == null;
        }
        // elst.h: Iterator::at_first
        public bool AtFirst()
        {
            Debug.Assert(list != null);
            return list!.Empty() || current == list.First() ||
                (current == null && prev == list.last && !ex_current_was_last);
        }
        // elst.h: Iterator::at_last
        public bool AtLast()
        {
            Debug.Assert(list != null);
            return list!.Empty() || current == list.last ||
                (current == null && prev == list.last && ex_current_was_last);
        }
        // elst.h: Iterator::cycled_list
        public bool CycledList()
        {
            Debug.Assert(list != null);
            return list!.Empty() || (current == cycle_pt && started_cycling);
        }
        // elst.h: Iterator::add_to_end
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
                list.last.next = new_element;
                list.last = new_element;
            }
        }
        // elst.h: Iterator::exchange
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
                    current.next = other_it.current;
                    other_it.next = other_it.current;
                    prev = current;
                }
                else
                {
                    prev!.next = other_it.current;
                    current.next = other_it.next;
                    other_it.current.next = current;
                    next = current;
                    other_it.prev = other_it.current;
                }
            }
            else
            {
                prev!.next = other_it.current;
                current.next = other_it.next;
                other_it.prev!.next = current;
                other_it.current.next = next;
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
        // elst.h: Iterator::length
        public int Length()
        {
            return list!.Length();
        }
        // elst.h: Iterator::sort
        public void Sort(Comparison<T> comparator)
        {
            Debug.Assert(list != null);
            list!.Sort(comparator);
            MoveToFirst();
        }
    }

    internal T? last;

    // elst.h: IntrusiveForwardList::First
    public T? First()
    {
        return last?.next;
    }
    // elst.h: IntrusiveForwardList::internal_clear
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
                ptr = next;
            }
        }
    }
    // elst.h: IntrusiveForwardList::deep_copy
    public void DeepCopy(IntrusiveForwardList<T> srcList, Func<T, T> copier)
    {
        Iterator from_it = new Iterator(srcList);
        Iterator to_it = new Iterator(this);
        for (from_it.MarkCyclePt(); !from_it.CycledList(); from_it.Forward())
        {
            to_it.AddAfterThenMove(copier(from_it.Data()));
        }
    }
    // elst.h: IntrusiveForwardList::empty
    public bool Empty()
    {
        return last == null;
    }
    // elst.h: IntrusiveForwardList::singleton
    public bool Singleton()
    {
        return last != null && last == last.next;
    }
    // elst.h: IntrusiveForwardList::shallow_copy
    public void ShallowCopy(IntrusiveForwardList<T> fromList)
    {
        last = fromList.last;
    }
    // elst.h: IntrusiveForwardList::assign_to_sublist
    public void AssignToSublist(Iterator startIt, Iterator endIt)
    {
        if (!Empty())
        {
            throw new TessErrorException("Destination list must be empty before extracting a sublist");
        }
        last = startIt.ExtractSublist(endIt);
    }
    // elst.h: IntrusiveForwardList::length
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
    // elst.h: IntrusiveForwardList::sort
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
    // elst.h: IntrusiveForwardList::add_sorted_and_find
    public T AddSortedAndFind(Comparison<T> comparator, bool unique, T newLink)
    {
        T new_link = newLink;
        if (last == null || comparator(last, new_link) < 0)
        {
            if (last == null)
            {
                new_link.next = new_link;
            }
            else
            {
                new_link.next = last.next;
                last.next = new_link;
            }
            last = new_link;
        }
        else
        {
            Iterator it = new Iterator(this);
            for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
            {
                T link = it.Data();
                int compare = comparator(link, new_link);
                if (compare > 0)
                {
                    break;
                }
                else if (unique && compare == 0)
                {
                    return link;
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
        return new_link;
    }
    // elst.h: IntrusiveForwardList::add_sorted
    public bool AddSorted(Comparison<T> comparator, bool unique, T newLink)
    {
        return AddSortedAndFind(comparator, unique, newLink) == newLink;
    }
}
