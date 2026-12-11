// Port of ccutil/clst.h (Tesseract 5.5.5): ConsList, also known as CLIST.
//
// A singly linked circular list of cons cells: each Link holds a reference to the data, so an
// object can be on many ConsLists at once. Iterator semantics are the same as in
// ConsList (see the rules there): release-build behavior, explicit iterator
// copies, StdAlgorithms.Sort for sorting.
//
// deep_clear in C++ deletes the data objects; here DeepClear() drops the links (the data is
// collected by the GC) and ShallowClear() does the same. Both are kept so ported call sites
// stay recognizable.

using System;
using System.Diagnostics;

namespace Tesseract.CCUtil;

internal sealed class ConsList<T>
    where T : class
{
    /// <summary>CLIST_LINK: a cons cell.</summary>
    internal sealed class Link
    {
        internal Link? next;
        internal T? data;
    }

    /// <summary>CLIST_ITERATOR.</summary>
    public sealed class Iterator
    {
        internal ConsList<T>? list;
        internal Link? prev;
        internal Link? current;
        internal Link? next;
        internal Link? cycle_pt;
        internal bool ex_current_was_last;
        internal bool ex_current_was_cycle_pt;
        internal bool started_cycling;

        /// <summary>Iterator with no list (upstream default constructor).</summary>
        // clst.h: Iterator::Iterator
        public Iterator()
        {

        }

        /// <summary>Iterator set to the start of <paramref name="listToIterate"/>.</summary>
        // clst.h: Iterator::Iterator
        public Iterator(ConsList<T> listToIterate)
        {
            SetToList(listToIterate);
        }

        /// <summary>Copy of another iterator: all fields copied (C++ copy by value).</summary>
        // clst.h: Iterator::Iterator (copy)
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

        /// <summary>Same as <see cref="Iterator(Iterator)"/>.</summary>
        // clst.h: Iterator::Iterator (copy)
        public Iterator Clone()
        {
            return new Iterator(this);
        }

        // clst.h: extract_sublist (private in upstream, used by assign_to_sublist).
        // clst.h: Iterator::extract_sublist
        internal Link ExtractSublist(Iterator otherIt)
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
            Link end_of_new_list = other_it.current!;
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

        // clst.h: Iterator::set_to_list
        public void SetToList(ConsList<T> listToIterate)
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
        // clst.h: Iterator::add_after_then_move
        public void AddAfterThenMove(T newData)
        {
            Debug.Assert(newData != null);
            Link new_element = list!.NewLink();
            new_element.data = newData;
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
        // clst.h: Iterator::add_after_stay_put
        public void AddAfterStayPut(T newData)
        {
            Debug.Assert(newData != null);
            Link new_element = list!.NewLink();
            new_element.data = newData;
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
        // clst.h: Iterator::add_before_then_move
        public void AddBeforeThenMove(T newData)
        {
            Debug.Assert(newData != null);
            Link new_element = list!.NewLink();
            new_element.data = newData;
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
        // clst.h: Iterator::add_before_stay_put
        public void AddBeforeStayPut(T newData)
        {
            Debug.Assert(newData != null);
            Link new_element = list!.NewLink();
            new_element.data = newData;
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
        // clst.h: Iterator::add_list_after
        public void AddListAfter(ConsList<T> listToAdd)
        {
            Debug.Assert(list != null && listToAdd != null);
            ConsList<T> list_to_add = listToAdd!;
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
        // clst.h: Iterator::add_list_before
        public void AddListBefore(ConsList<T> listToAdd)
        {
            Debug.Assert(list != null && listToAdd != null);
            ConsList<T> list_to_add = listToAdd!;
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
        // clst.h: Iterator::data
        public T Data()
        {
            Debug.Assert(list != null && current != null);
            return current!.data!;
        }
        // clst.h: Iterator::data_relative
        public T DataRelative(int offset)
        {
            Debug.Assert(list != null && !list.Empty() && offset >= -1);
            Link? ptr;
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
            return ptr!.data!;
        }
        // clst.h: Iterator::forward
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
            return current!.data;
        }
        // elst2.h: ELIST2_ITERATOR::backward. Upstream TabVector_IT is an ELIST2 iterator, which has
        // prev links. ConsList links are singly linked, so the predecessor of a link is found by
        // walking the circular list from its last element.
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
                current = Predecessor(current);
            }
            else
            {
                if (ex_current_was_cycle_pt)
                {
                    cycle_pt = prev;
                }
                current = prev;
            }
            Debug.Assert(current != null);
            prev = Predecessor(current!);
            return current!.data;
        }

        // Returns the link that comes before the given link in the circular list.
        private Link Predecessor(Link link)
        {
            Link walk = list!.last!;
            while (walk.next != link)
            {
                walk = walk.next!;
            }
            return walk;
        }

        // clst.h: Iterator::extract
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
            T? extracted_data = current!.data;
            current.next = null;
            current = null;
            return extracted_data;
        }
        // clst.h: Iterator::move_to_first
        public T? MoveToFirst()
        {
            Debug.Assert(list != null);
            current = list!.First();
            prev = list.last;
            next = current?.next;
            return current?.data;
        }
        // clst.h: Iterator::move_to_last
        public T? MoveToLast()
        {
            Debug.Assert(list != null);
            while (current != list!.last)
            {
                Forward();
            }
            return current?.data;
        }
        // clst.h: Iterator::mark_cycle_pt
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
        // clst.h: Iterator::empty
        public bool Empty()
        {
            Debug.Assert(list != null);
            return list!.Empty();
        }
        // clst.h: Iterator::current_extracted
        public bool CurrentExtracted()
        {
            return current == null;
        }
        // clst.h: Iterator::at_first
        public bool AtFirst()
        {
            Debug.Assert(list != null);
            return list!.Empty() || current == list.First() ||
                (current == null && prev == list.last && !ex_current_was_last);
        }
        // clst.h: Iterator::at_last
        public bool AtLast()
        {
            Debug.Assert(list != null);
            return list!.Empty() || current == list.last ||
                (current == null && prev == list.last && ex_current_was_last);
        }
        // clst.h: Iterator::cycled_list
        public bool CycledList()
        {
            Debug.Assert(list != null);
            return list!.Empty() || (current == cycle_pt && started_cycling);
        }
        // clst.h: Iterator::add_to_end
        public void AddToEnd(T newData)
        {
            Debug.Assert(list != null && newData != null);
            if (AtLast())
            {
                AddAfterStayPut(newData);
            }
            else if (AtFirst())
            {
                AddBeforeStayPut(newData);
                list!.last = prev;
            }
            else
            {
                Link new_element = list!.NewLink();
                new_element.data = newData;
                new_element.next = list!.last!.next;
                list.last.next = new_element;
                list.last = new_element;
            }
        }
        // clst.h: Iterator::exchange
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
            Link old_current = current;
            current = other_it.current;
            other_it.current = old_current;
        }
        // clst.h: Iterator::length
        public int Length()
        {
            return list!.Length();
        }
        // clst.h: Iterator::sort
        public void Sort(Comparison<T> comparator)
        {
            Debug.Assert(list != null);
            list!.Sort(comparator);
            MoveToFirst();
        }
    }

    internal Link? last;

    // Links that RecycleLinks took out of this list. NewLink hands them out again. Only a list that its owner
    // empties with RecycleLinks has any; for every other list NewLink is a plain allocation.
    private Link? free_links;

    // A new cons cell (the C++ "new CLIST_LINK").
    private Link NewLink()
    {
        Link? link = free_links;
        if (link == null)
        {
            return new Link();
        }
        free_links = link.next;
        link.next = null;
        return link;
    }

    // Empties the list like ShallowClear, and keeps the links for NewLink. The caller must not use an
    // iterator of this list across the call (the same rule as after the C++ shallow_clear).
    internal void RecycleLinks()
    {
        if (!Empty())
        {
            Link? ptr = last!.next;
            last.next = null;
            last = null;
            while (ptr != null)
            {
                Link? next = ptr.next;
                ptr.data = null;
                ptr.next = free_links;
                free_links = ptr;
                ptr = next;
            }
        }
    }

    // clst.h: ConsList::First
    private Link? First()
    {
        return last?.next;
    }
    // clst.h: ConsList::shallow_clear
    public void ShallowClear()
    {
        if (!Empty())
        {
            Link? ptr = last!.next;
            last.next = null;
            last = null;
            while (ptr != null)
            {
                Link? next = ptr.next;
                ptr.next = null;
                ptr = next;
            }
        }
    }
    // clst.h: ConsList::internal_deep_clear
    public void DeepClear()
    {
        ShallowClear();
    }
    // clst.h: ConsList::empty
    public bool Empty()
    {
        return last == null;
    }
    // clst.h: ConsList::singleton
    public bool Singleton()
    {
        return last != null && last == last.next;
    }
    // clst.h: ConsList::shallow_copy
    public void ShallowCopy(ConsList<T> fromList)
    {
        last = fromList.last;
    }
    // clst.h: ConsList::assign_to_sublist
    public void AssignToSublist(Iterator startIt, Iterator endIt)
    {
        if (!Empty())
        {
            throw new TessErrorException("Destination list must be empty before extracting a sublist");
        }
        last = startIt.ExtractSublist(endIt);
    }
    // clst.h: ConsList::length
    public int Length()
    {
        int count = 0;
        if (last != null)
        {
            count = 1;
            for (Link? it = last.next; it != last; it = it!.next)
            {
                count++;
            }
        }
        return count;
    }
    // clst.h: ConsList::sort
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
    // clst.h: ConsList::add_sorted
    public bool AddSorted(Comparison<T> comparator, bool unique, T newData)
    {
        T new_data = newData;
        if (last == null || comparator(last.data!, new_data) < 0)
        {
            Link new_element = NewLink();
            new_element.data = new_data;
            if (last == null)
            {
                new_element.next = new_element;
            }
            else
            {
                new_element.next = last.next;
                last.next = new_element;
            }
            last = new_element;
            return true;
        }
        else if (!unique || !ReferenceEquals(last.data, new_data))
        {
            Iterator it = new Iterator(this);
            for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
            {
                T data = it.Data();
                if (ReferenceEquals(data, new_data) && unique)
                {
                    return false;
                }
                if (comparator(data, new_data) > 0)
                {
                    break;
                }
            }
            if (it.CycledList())
            {
                it.AddToEnd(new_data);
            }
            else
            {
                it.AddBeforeThenMove(new_data);
            }
            return true;
        }
        return false;
    }

    // clst.h: ConsList::set_subtract
    public void SetSubtract(Comparison<T> comparator, bool unique, ConsList<T> minuend, ConsList<T> subtrahend)
    {
        ShallowClear();
        Iterator m_it = new Iterator(minuend);
        Iterator s_it = new Iterator(subtrahend);
        for (m_it.MarkCyclePt(); !m_it.CycledList(); m_it.Forward())
        {
            T minu = m_it.Data();
            T? subtra = null;
            if (!s_it.Empty())
            {
                subtra = s_it.Data();
                while (!s_it.AtLast() && comparator(subtra, minu) < 0)
                {
                    s_it.Forward();
                    subtra = s_it.Data();
                }
            }
            if (subtra == null || comparator(subtra, minu) != 0)
            {
                AddSorted(comparator, unique, minu);
            }
        }
    }
}
